# Plan técnico: integración Mercado Pago en AuthCraft

**Fecha**: 2026-12-05 | **Rama actual**: `main` | **Estado**: propuesta

La fuente funcional y contrato compartido se encuentran en `leoperetti/authcraft-workspace`, `specs/006-mercado-pago-cuotas/spec.md` y `contracts/payment-flow.md` de la misma carpeta. Coordinar cambios con `leoperetti/cekide-api`, `specs/002-pago-cuotas/`. Las referencias corresponden a esta funcionalidad y estarán disponibles en las ramas que la incorporen.

## Alcance y arquitectura

Agregar un módulo backend reutilizable de Checkout Pro con preferencias, no un microservicio. Solo Cekide autenticado como servicio puede crear o leer intentos para su tenant y comercio configurados. La API recibe `consumerReference`, importe y moneda calculados por Cekide; nunca acepta URLs arbitrarias. Una identidad de servicio separada por entorno se guarda en el almacén aprobado, rota y se vincula en servidor al tenant; no se confía en un JWT de alumno para cobrar.

Persistir intento, solicitud lógica, preferencias, recursos de pago verificados y recepción durable de notificaciones en `authcraft-db`. Crear restricciones de unicidad y repositorios por tabla. Un webhook público verifica firma oficial, persiste antes de responder y un worker consulta el recurso oficial. Recuperar periódicamente los intentos sin notificación y actualizar los que tengan reversos. Una creación de resultado desconocido jamás se reenvía a ciegas: recuperar únicamente con evidencia inequívoca; si no es posible, marcar `creation_unknown` y escalar.

Persistir el UUID de intento antes de crear la preferencia y enviarlo como `external_reference` inmutable. Sin ID de pago recibido, buscar mediante `GET /v1/payments/search` por esa referencia con la credencial de cuenta/entorno, recorrer todas las páginas y consultar cada ID por `/v1/payments/{id}` antes de procesarlo. Validar cuenta, referencia exacta, importe, moneda, monto reembolsado y estado vigente. Conservar `refundedAmount` mapeado de `transaction_amount_refunded`, nullable si no se verifica y nunca cero supuesto; un aprobado reembolsado se concilia, no se acredita. Una búsqueda vacía o pendiente no acredita ni libera el intento; un error se registra y reintenta. Respetar el horizonte de doce meses y los intervalos menores de 365 días, sin omitir pagos pendientes antiguos; escalar intentos que no puedan recuperarse. Esta búsqueda descubre pagos, no demuestra ausencia de una preferencia ni recupera su URL tras una creación incierta.

Continuar buscando por referencia aunque existan IDs conocidos. Fragmentar ventanas al alcanzar el techo preventivo de 10000 resultados o límites de offset/filas, con cobertura de fronteras y deduplicación; una búsqueda no completada queda explícitamente registrada. Confirmar el límite exacto del proveedor antes de implementar. Ante `creation_unknown`, buscar antes de cualquier recuperación y no reenviar creación por ausencia de pagos.

No usar una transacción distribuida. Cekide consulta estado con reintentos y aplica en su propia base. Una cuenta por entorno; importes completos y una sola forma de pago por checkout. Si no puede garantizarse en el proveedor, se bloquea la habilitación hasta diseñar conciliación de órdenes multipartes.

## Contratos y datos

Exponer verificación autenticada de referencias asociadas al intento para el dueño a través de Cekide. Persistir cada verificación y recursos del proveedor; resultados `approved/pending/unverified`, con `statusDetail` y `refundedAmount`. GET y `/verify` incluyen `recoveryStatus=complete/incomplete/failed` y `lastVerifiedAt` UTC nullable, que solo avanza con ciclo completo; `/verify` incompleto/fallido es `unverified` y no oculta errores HTTP. No agregar operador, adjuntos ni Claims en AuthCraft. `/release` y `retry_safe` están fuera del MVP; ningún resultado de verificación autoriza otro cobro.

Creación en curso responde `200 creating` sin URL; checkout nuevo disponible `201`, existente `200`. Implementar `/acknowledge` de servicio como acuse idempotente del consumidor, con ID ya asociado y fecha/actor del servidor; no altera estados financieros. Consultar cada 30 segundos los primeros 15 minutos y después cada 5 minutos hasta recibir el acuse, entonces cada 24 horas. Persistir programación y alertas; backoff 30-900 segundos, respeto de `Retry-After` y límites por cuenta. Alertar tras 15 minutos desde una recuperación vencida sin completar; avisar 30 días antes de perder cobertura y mantener evidencia/IDs conocidos sin declarar completa una búsqueda recortada. Validar esta política en sandbox antes de activar.

Implementar exactamente rutas, propiedades JSON `camelCase`, estados, errores y reglas de idempotencia en el contrato compartido. `amount` positivo decimal de escala 2, `currency` ISO mayúscula de 3 letras, UUIDs y marcas UTC. Una solicitud lógica `(tenant_id, consumer_reference)` es única en la base; cambio de datos para la misma referencia produce `409`. Registrar cada ID de pago por cuenta/entorno, sin truncar ni perder precisión. No almacenar credenciales en tablas ni logs.

## Gate constitucional

- Respetar API/Application/Domain/Infrastructure y un repositorio por tabla con interfaces en Infrastructure; SQL en `authcraft-db` con nombres snake_case.
- Secretos: user-secrets en Development, Key Vault en Staging/Production, documentar todas las claves y aislamiento. La conexión de DB mantiene sus fuentes exclusivas.
- Pruebas focalizadas, build Release del API y MSBuild del SQL project; revisar scripts, reportes, integridad, hashes y restricciones confiables antes de cualquier publicación.
- Producción continúa bloqueada hasta aprobación efectiva y cumplimiento de los controles existentes. No incluir cambios de despliegue no solicitados.

## Verificación y entrega

Usar proveedor simulado para firma inválida, reintentos, concurrencia, datos discrepantes y resultados desordenados; probar SQL Server local aislado y sandbox del proveedor. Habilitar solo tras la integración de los tres repositorios, conciliación y validación de la variante seleccionada de Checkout Pro.
