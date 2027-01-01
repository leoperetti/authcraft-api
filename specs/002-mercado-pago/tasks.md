# Tareas: integración Mercado Pago en AuthCraft

**Fuente**: `leoperetti/authcraft-workspace`, `specs/006-mercado-pago-cuotas/{spec.md,plan.md,data-model.md,contracts/payment-flow.md}`. Plan local: [plan.md](./plan.md). Los IDs son exclusivos entre los tres repositorios.

## Fase 1: preparación

- [X] T020 Verificar credenciales de prueba, variante de preferencias y restricción de un medio de pago; documentar configuración y limitaciones en `docs/mercado-pago.md`.
  Confirmar `transaction_amount_refunded` en sandbox para pago sin reembolso, parcial y total; si falta, validar fuente alternativa oficial y agregación confiable antes de usarla.
  Verificar máximo de offset/filas y viabilidad de cadencia, límites de cuenta y `Retry-After` del contrato; no habilitar si las capacidades requeridas no se demuestran.
- [X] T021 Configurar identidad de servicio restringida por tenant y entorno, secretos y URL fija de retorno, y documentar fuentes en `authcraft-api/Program.cs` y `docs/mercado-pago.md`.

## Fase 2: fundamentos

- [X] T022 Crear pruebas de autenticación de servicio, tenant ajeno y secreto inválido en `authcraft-api.Tests/PaymentServiceAuthorizationTests.cs`, antes de implementar autorización.
- [X] T023 Crear tablas versionadas en `authcraft-db/Tables/payment_attempts.sql`, `authcraft-db/Tables/payment_provider_results.sql` y `authcraft-db/Tables/payment_notifications.sql`: UUID, tenant y referencia no nulos, importe positivo escala 2, moneda de 3 mayúsculas, identificadores externos sin truncar, fechas UTC y restricciones únicas por tenant/referencia y cuenta/ID.
  Conservar `status_detail` nullable y monto reembolsado decimal nullable entre cero e importe original; exponer `statusDetail` y `refundedAmount`. Null no equivale a cero; valores inválidos requieren revisión y evidencia, sin corrección silenciosa.
  Persistir `recovery_status=complete/incomplete/failed`, inicialmente `incomplete`, y `last_verified_at` UTC nullable, inicialmente null; la fecha solo avanza tras ciclo completo y se conserva ante incompleto/fallido.
  Persistir en el intento acuse único con ID asociado, actor de servicio y `acknowledged_at` UTC nullable; misma entrada conserva fecha, otra produce conflicto. Conservar próxima ejecución y comienzo de falla UTC para no reiniciar cadencia ni alertas al reiniciar.
- [X] T024 Crear entidades y repositorios por tabla con interfaces internas en `Domain/Payments/` e `Infrastructure/Repositories/Payments/`; mantener estados `creating`, `open`, `approved`, `rejected`, `cancelled`, `creation_unknown`, `review`.
  Incluir persistencia versionada de verificaciones en `authcraft-db/Tables/payment_verifications.sql`, su entidad y repositorio por tabla con referencias asociadas, fecha, resultado y evidencia verificada; sin adjuntos.

## Fase 3: US1 - cobro y acreditación

**Prueba independiente**: crear intento de servicio y verificar un pago aprobado único desde Cekide, incluso al repetir notificaciones.

- [X] T025 [P] [US1] Crear pruebas de propiedades JSON `camelCase`, creación idempotente, rechazo de montos inválidos y conflicto por misma referencia con datos distintos en `authcraft-api.Tests/PaymentAttemptsTests.cs`.
  Cubrir `200 creating` sin URL, `201` checkout nuevo disponible, `200` existente y acuse de servicio: permisos/ámbito, referencias asociadas, duplicado con fecha original, conflicto y acuse posterior a reverso sin cambio financiero.
- [X] T026 [P] [US1] Crear pruebas de firma, persistencia previa al acuse, validación de cuenta/referencia/monto/moneda y notificaciones duplicadas o reordenadas en `authcraft-api.Tests/MercadoPagoWebhookTests.cs`.
- [X] T027 [US1] Implementar creación y recuperación idempotente por referencia en `Application/Services/PaymentAttemptService.cs` e `Infrastructure/Repositories/Payments/`; persistir el UUID de intento antes del envío y usarlo como `external_reference` inmutable, manteniendo bloqueado un resultado incierto.
  Ante `creation_unknown`, buscar por referencia antes de cualquier recuperación; no reenviar creación tras resultado vacío.
- [X] T028 [US1] Implementar cliente de preferencias, búsqueda paginada `/v1/payments/search` por `external_reference` y consulta `/v1/payments/{id}` mediante API/SDK oficial en `Infrastructure/Payments/MercadoPagoClient.cs`; sin reenvío ciego tras timeout.
- [X] T029 [US1] Implementar POST/GET restringidos de `contracts/payment-flow.md` en `authcraft-api/Controllers/PaymentAttemptsController.cs`.
  Incluir `/acknowledge` idempotente y auditado con referencias vinculadas; el acuse cambia frecuencia, no estados financieros ni cobertura.
- [X] T030 [US1] Implementar webhook firmado y procesamiento durable en `authcraft-api/Controllers/MercadoPagoWebhookController.cs` y `Infrastructure/Payments/`; devolver éxito solo tras persistencia.

## Fase 4: US2 - resultados y recuperación

**Prueba independiente**: simular pendientes, rechazo, cancelación, pérdida de webhook y timeout de creación sin falso éxito ni segundo cobro ciego.

- [X] T031 [US2] Añadir pruebas de recuperación sin webhook ni ID conocido mediante `external_reference`, paginación, varios pagos, referencia/cuenta/importe/moneda discrepantes, pagos pendientes antiguos, búsqueda vacía, error de búsqueda, límite temporal, creación incierta y estados obsoletos en `authcraft-api.Tests/PaymentRecoveryTests.cs`.
  Cubrir búsqueda con IDs ya conocidos, fragmentación al techo preventivo 10000/error de límite, fronteras duplicadas, ventana no subdivisible y `statusDetail` nullable.
  Probar vacío completo, resultados parciales, falla total, recurso inaccesible/dato necesario ausente y completo seguido de falla: estado correcto y fecha que solo avanza con `complete`. Cubrir webhook aislado y ciclos concurrentes sin sobrescritura de resultados recientes.
  Con reloj controlado, cubrir 30 segundos/15 minutos/5 minutos, cambio a 24 horas solo tras acuse, backoff 30-900 segundos y `Retry-After` mayor al máximo, alerta por consulta vencida (no diaria aún no vencida), reinicios y aviso 30 días antes de perder cobertura.
- [X] T032 [US2] Implementar worker de recuperación por `external_reference` y seguimiento por IDs conocidos en `Infrastructure/Payments/PaymentRecoveryWorker.cs`; recorrer páginas, verificar cada pago con el procesamiento del webhook, respetar doce meses e intervalos menores de 365 días, escalar intentos no recuperables y registrar errores sin tratarlos como resultados vacíos. No cancelar ni liberar por una búsqueda vacía.
  Buscar también con IDs conocidos, fragmentar por tiempo ante techo preventivo 10000/límite del proveedor, deduplicar fronteras y registrar cobertura incompleta si no puede continuarse; confirmar el máximo exacto antes de implementar.
  Publicar `incomplete` al comenzar y estado final con resultados coherentes; `complete` exige todas las páginas/ventanas y recursos conocidos/descubiertos verificados, `failed` ninguna consulta válida por falla. Solo ciclo completo avanza `lastVerifiedAt`; serializar ciclos por intento y recuperar tras webhook sin declarar cobertura por un recurso aislado.
  Implementar cadencia y alertas de la política operativa, persistir programación, aplicar límites por cuenta también a eventos/verificaciones, cambiar a diario solo tras acuse y emitir evidencia de pérdida próxima/efectiva de cobertura, sin purga ni bloqueo del procesamiento de IDs conocidos.
- [X] T033 [US2] Exponer todos los resultados verificados y estado recuperable sin inventar cancelación en `Application/Services/PaymentAttemptService.cs`.
  Incluir `recoveryStatus` y `lastVerifiedAt` en GET sin convertir datos parciales o errores en ausencia de pagos.

## Fase 5: US3 - discrepancias

**Prueba independiente**: dos cobros o una devolución aparecen en la lectura de resultados sin pérdida de evidencia ni duplicación.

- [X] T034 [US3] Probar múltiples IDs, diferencias de importe/moneda y reversos en `authcraft-api.Tests/PaymentReconciliationTests.cs`.
  Probar también referencias ajenas, rechazo que no habilita otro cobro, resultados discrepantes/incompletos, aprobado con reembolso parcial/total, monto reembolsado ausente/inválido, cambios posteriores a una verificación y fallas explícitas del proveedor.
  Probar `/verify` con aprobado conocido pero recuperación incompleta/fallida: `unverified`, sin avance de `lastVerifiedAt`; falla del proveedor conserva error HTTP y auditoría.
- [X] T035 [US3] Conservar todos los recursos y cambios verificados, identificar discrepancias y exponerlos a Cekide en `Infrastructure/Payments/` y `authcraft-api/Controllers/PaymentAttemptsController.cs`.
  Implementar `/verify` del contrato, persistir verificaciones `approved/pending/unverified` y recursos con `statusDetail` y `refundedAmount`, mapeando `transaction_amount_refunded`; un aprobado exige monto reembolsado cero verificado. Reembolsos generan conciliación; dato ausente no se convierte a cero. No implementar resultados ni endpoints de desbloqueo.
  Ejecutar recuperación de cobertura completa en `/verify`, incluir `recoveryStatus` y `lastVerifiedAt` y persistir `unverified` ante `incomplete/failed`; distinguir `verifiedAt` de la última recuperación completa y no ocultar errores del proveedor.

## Fase final

- [X] T036 Documentar configuración, monitoreo, rotación, investigación de `creation_unknown` y activación controlada en `docs/mercado-pago.md`.
- [X] T037 Ejecutar tests, build Release y build SQL; revisar evidencia local de publicación y validar el esquema en base local aislada según `specs/002-mercado-pago/plan.md`.
  Estado 2026-12-10: API Release y DACPAC Release pasan. El DACPAC se publicó
  y verificó en `authcraft_development` de LocalDB mediante reporte/script
  revisados; las 17 tablas existen y los constraints de pagos están habilitados
  y confiables. Las 23 pruebas focalizadas de pagos, los 10 tests SQL de
  invitaciones y los 2 escenarios SQL locales pasan. La suite completa ejecutó
  303 pruebas; 298 quedan verificadas verdes/omitidas por alcance y cuatro
  pruebas no relacionadas permanecen fallando por mensajes de configuración y
  el slug `cekide-app` frente a `cekide-gym-web`. Esta tarea cierra la
  validación técnica local del módulo; el despliegue coordinado permanece en
  el gate `authcraft-workspace` T019.

## Dependencias

T020-T024 preceden T025-T030; T031-T033 y T034-T035 requieren el mecanismo de US1. Las pruebas T025/T026 pueden hacerse en paralelo antes de sus implementaciones. US1 es el primer corte demostrable; no habilitar cobros reales hasta que US2, US3 y las tareas coordinadas de Cekide y frontend estén completos.

## Estado de verificación

- T020 cerró con aceptación explícita de las limitaciones del proveedor:
  credenciales, comprador sandbox, Preferences, pagos, recuperación y
  reembolsos quedaron demostrados; `live_mode=true` se trata como telemetría
  ambigua y nunca como autorización de producción; la ausencia observada de
  pagos combinados no se presenta como garantía universal; el límite exacto de
  búsqueda permanece indeterminado y AuthCraft conserva fragmentación y techo
  preventivo. WCS-63919 cerró la política `429/Retry-After`: respetar header en
  sus dos formatos y usar backoff con jitter si falta, sin provocar carga.
- T021-T036 tienen implementación y pruebas/build focalizados verificados.
- T037 completó build, publicación y validación local. La suite completa conserva
  cuatro fallas no relacionadas indicadas arriba; el módulo Mercado Pago queda
  íntegramente verde en las pruebas focalizadas. Estas fallas deben corregirse o
  aceptarse explícitamente fuera del gate de T020/T079/T019.

## Ampliación: cuenta vendedora por aplicación/tenant (FR-013, FR-021)

**Objetivo**: AuthCraft, como servicio compartido, asigna una cuenta exclusiva por tenant y entorno; cada API consumidora usa su propia identidad y cuenta. El superadmin configura o reemplaza la cuenta sin exponer secretos.

**Prueba independiente**: configurar dos tenants con cuentas distintas, crear un intento en cada uno y reemplazar la primera cuenta. La cuenta nueva procesa solo intentos nuevos; la anterior conserva recuperación y webhook para sus intentos, sin acceso cruzado.

### Fundamentos: pruebas primero y persistencia

- [X] T057 [P] Escribir pruebas SQL fallidas de unicidad por tenant/cuenta/entorno, integridad de la asociación inmutable, concurrencia, backfill legado y restricciones confiables en `authcraft-api.Tests/SellerAccountSqlTests.cs`.
- [X] T058 Implementar esquema versionado, entidades y repositorios por tabla en `authcraft-db/Tables/seller_accounts.sql`, `authcraft-db/Tables/payment_attempts.sql`, `Domain/Payments/`, `Infrastructure/Data/Configurations/`, `Infrastructure/Repositories/Payments/` y `authcraft-db/authcraft-db.sqlproj`. Asociación: «UUID opaco, `tenant_id` existente, `environment` (`test` o `production`), `provider_account_id` como texto no truncado, estado `active` o `retained`, fecha UTC y actor de creación»; «identidad de cuenta y tenant inmutables», «como máximo una activa por tenant/entorno» y cuenta/entorno exclusiva de un tenant aun durante recuperación histórica. Intento: «`seller_association_id`: referencia inmutable a la asociación de la cuenta original; relación consistente con tenant, cuenta y entorno». Guardar referencia de secreto, versión y URL de retorno HTTPS aprobada por tenant/entorno, no secretos; preservar UUID, `consumer_reference`, estados y claves de idempotencia existentes. Preparar migración de intentos por tenant/cuenta/entorno; discrepancias o credenciales no verificables bloquean el corte.
- [X] T059 [P] Escribir pruebas fallidas de `GET`/`PUT` de cuenta para superadmin y rechazo de otros roles, cuenta ajena, `expectedVersion`, idempotencia, auditoría, validación de proveedor y respuestas sanitizadas en `authcraft-api.Tests/SellerAccountAdministrationTests.cs`.
- [X] T060 [P] Escribir pruebas fallidas de escritura/lectura/rotación de secretos, denegación del almacén, fallas entre almacén y SQL, reintento tras commit y limpieza segura de huérfanos en `authcraft-api.Tests/SellerAccountSecretStoreTests.cs`.
- [X] T061 Implementar almacén de secretos escribible por entorno y adaptador de prueba aislado en `Infrastructure/Payments/SellerAccountSecretStore.cs`, `Infrastructure/DependencyInjection.cs` y `Infrastructure/Infrastructure.csproj`; usar Key Vault aprobado, permisos mínimos y versiones opacas, nunca persistir secretos en SQL, logs ni configuración de navegador. Añadir dependencias solo si el adaptador las requiere.
- [X] T062 Implementar alta, reemplazo y rotación idempotentes en `Application/Services/SellerAccountService.cs` y los repositorios de `Infrastructure/Repositories/Payments/`: verificar ID de cuenta contra proveedor, preparar secretos y activar con versión esperada y auditoría en transacción SQL; un error o conflicto conserva la activa anterior. Reconciliar fallas parciales sin borrar secretos referenciados; mantener `retained` mientras haya seguimiento o notificaciones históricas.
- [X] T063 Implementar administración `GET`/`PUT /api/tenants/{tenantId}/mercado-pago/account` con `SuperadminOnly` en `authcraft-api/Controllers/SellerAccountController.cs`, según `authcraft-workspace:specs/006-mercado-pago-cuotas/contracts/seller-account.md`: entorno del servidor, `expectedVersion`, `Idempotency-Key`, `200/400/401/403/404/409/503`, actor/fecha auditados y ninguna credencial en respuesta o error.
- [X] T064 [P] Escribir pruebas fallidas de autenticación de dos identidades de servicio, tenant/entorno cruzados, rotación y clave inválida en `authcraft-api.Tests/PaymentServiceAuthorizationTests.cs`.
- [X] T065 Resolver cada identidad de servicio a un solo tenant/entorno autorizado en `authcraft-api/Authentication/PaymentServiceAuthenticationHandler.cs`, `authcraft-api/Controllers/PaymentAttemptsController.cs` e `Infrastructure/DependencyInjection.cs`; conservar el contrato y la comparación segura, sin confiar en tenant/cuenta del body ni usar una cuenta global por defecto.

### US1: creación por cuenta del tenant

**Prueba independiente**: dos servicios autenticados crean intentos con cuentas y URLs de retorno distintas; un tenant sin cuenta o con secreto inaccesible recibe error explícito y no se envía una preferencia.

- [X] T066 [US1] Escribir pruebas fallidas de reserva concurrente, asociación y URL fijadas por tenant, respuesta perdida/reintento tras reemplazo, ausencia de cuenta y acceso cruzado en `authcraft-api.Tests/PaymentAttemptsTests.cs` y `authcraft-api.Tests/MercadoPagoClientTests.cs`.
- [X] T067 [US1] Resolver cuenta activa y URL HTTPS aprobada por tenant/entorno, fijarlas atómicamente antes de crear preferencia y reutilizar asociación histórica al repetir en `Application/Services/PaymentAttemptService.cs`, `Infrastructure/Repositories/Payments/PaymentAttemptRepository.cs` e `Infrastructure/Payments/MercadoPagoClient.cs`; seleccionar credenciales por asociación, no compartir token global ni aceptar callback del solicitante.

### US2: recuperación con cuenta original

**Prueba independiente**: reemplazar la cuenta mientras un intento está abierto, perder el webhook y recuperar el pago con las credenciales de la cuenta anterior; una credencial revocada genera error y alerta sin consultar otra cuenta.

- [X] T068 [US2] Escribir pruebas fallidas en `authcraft-api.Tests/PaymentRecoveryTests.cs` y `authcraft-api.Tests/MercadoPagoWebhookTests.cs` para dos tenants, reemplazo, rotación de firma, webhook legado, ruta desconocida, firma inválida, duplicados, eventos tardíos y secreto histórico inaccesible.
- [X] T069 [US2] Adaptar `Infrastructure/Payments/PaymentRecoveryWorker.cs`, `Infrastructure/Payments/MercadoPagoWebhookProcessor.cs` y `authcraft-api/Controllers/MercadoPagoWebhookController.cs` para resolver la asociación fijada, validar firma de la ruta opaca antes de persistir, consultar proveedor y contrastar tenant/cuenta/entorno; conservar ruta legado inequívoca y firmas anteriores durante transición validada. Mantener cadencia, evidencia y error explícito sin usar otra cuenta.

### US3: verificación y conciliación aisladas

**Prueba independiente**: un cobro duplicado o reembolsado de la cuenta original queda disponible para conciliación solo en el tenant asociado, incluso tras el reemplazo.

- [X] T070 [US3] Escribir y confirmar primero pruebas fallidas de verificación y reconciliación multicuenta en `authcraft-api.Tests/PaymentReconciliationTests.cs`; adaptar después `Application/Services/PaymentAttemptService.cs` e `Infrastructure/Payments/PaymentRecoveryWorker.cs` para rechazar referencias ajenas, conservar cobros/reembolsos y no acreditar datos incompletos ni cambiar la cuenta de intentos históricos.

### Cierre y validación

- [X] T071 Documentar aprovisionamiento por tenant, permisos de Key Vault, rotación, migración y rollback en `docs/mercado-pago.md`; ejecutar pruebas enfocadas, build Release y build SQL de `authcraft-db/authcraft-db.sqlproj`, revisar DeployReport/SQL/hashes y aplicar el esquema solo a SQL Server local aislado tras verificar destino y controles de la constitución. Comprobar migración sin cambios de identidad ni pérdida de seguimiento.

**Dependencias de ampliación**: T057 precede T058; T059 y T060 pueden escribirse en paralelo con T057; T058 y T060 preceden T061-T063; T064 precede T065; T058/T061/T065 preceden T066-T067; T067 y T068 preceden T069; T069 precede T070; T071 requiere T058-T070. Las tareas del portal y validación T072-T075/T078-T079 y de Cekide T076-T077 están en sus respectivos repositorios. T037 ya cerró la validación técnica local; no habilitar producción hasta completar T020 y los gates coordinados T079/T019 de sandbox, despliegue y rollback.
