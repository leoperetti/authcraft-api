# Mercado Pago: preparación de prueba

Este documento registra la investigación de T020. La ampliación multitenant aún
no está completa y la activación de cobros permanece bloqueada hasta completar las
validaciones de sandbox y las tareas de los tres repositorios.

## Asociación por tenant: avance local

El esquema incorpora asociaciones versionadas, con una cuenta activa
por tenant/entorno, reserva exclusiva de la cuenta y referencias opacas a
secretos. Las consultas están acotadas por tenant y entorno, y los intentos,
notificaciones y recuperaciones usan la asociación histórica. No habilitar
cobros por este avance.

Las pruebas SQL requieren una base dedicada ya aprovisionada y revisada en
localhost o LocalDB con nombre `authcraft_seller_test_<sufijo>`. Configurar su
conexión en `AUTHCRAFT_SELLER_TEST_SQL_CONNECTION` y ejecutar
`dotnet test authcraft-api.Tests/authcraft-api.Tests.csproj --filter FullyQualifiedName~SellerAccountSqlTests`.
No apuntar la variable a una base compartida. Antes de publicar el esquema,
revisar el informe, el SQL generado, el destino y los hashes conforme a la
constitución.

Actualización 2026-12-26: las asociaciones, el backfill seguro de intentos,
la API administrativa, el almacén versionado de secretos y las identidades
de servicio acotadas están implementados. La recuperación y las notificaciones
resuelven la asociación histórica del intento; el webhook legado solo se
asocia por su tenant/cuenta original. La recuperación de intentos existentes
está bloqueada hasta ejecutar el backfill con una asociación exacta por
tenant, cuenta y entorno.

El alta administrativa usa `GET/PUT
/api/tenants/{tenantId}/mercado-pago/account` con política `SuperadminOnly`.
Las credenciales se validan mediante `/users/me`, se guardan como versiones en
Key Vault y SQL solo contiene referencias opacas. La configuración
`SellerAccounts:ReturnUrls:<tenantId>:<environment>` debe registrar una URL
HTTPS aprobada por tenant; una ausencia bloquea el alta con `400`. En
Staging/Production se usa el Key Vault configurado por `KeyVault:Name` y los
identificadores administrados necesitan permisos de lectura/escritura y
eliminación sobre los secretos de vendedor. No registrar esos valores en
archivos JSON.

Las identidades de servicio deben configurarse como
`MercadoPago:ServiceIdentities` con `subject`, `secret`, `tenantId` y
`environment`. Un secreto resuelve una sola identidad y el controlador no
acepta tenant/entorno desde el body. La configuración global de una cuenta
única queda solo como compatibilidad para el backfill y el webhook legado;
los intentos nuevos se crean con la asociación activa y una URL opaca de
webhook. Después de reemplazarla, recuperación y webhooks continúan usando la
asociación fijada en el intento.

Para Development, `MercadoPago:NotificationUrl` puede apuntar temporalmente a
un túnel HTTPS público. El valor actual de Quick Tunnel es efímero y debe
actualizarse y reiniciar la API cada vez que cambie. No usar un túnel anónimo
como URL permanente de Staging o Production.

Las rotaciones de la firma conservan versiones anteriores durante
`SellerAccounts:WebhookSignatureTransition` (siete días por defecto). La ruta
opaca acepta la firma vigente y versiones anteriores dentro de esa ventana;
la ruta legado resuelve únicamente la asociación original configurada. La
deduplicación incluye tenant, asociación y entrega, de modo que un identificador
repetido entre cuentas históricas no oculta el evento correcto. En Testing se
usa el adaptador en memoria; Development también usa ese almacén aislado y
volátil, sin `KeyVault:Name`. Staging y Production requieren `KeyVault:Name`
al activar la administración, con identidad administrada con
permisos mínimos para crear, leer, versionar y eliminar secretos huérfanos.

Migración y rollback: publicar primero el DACPAC revisado y verificar hashes,
constraint trust, tabla de versiones y asociación de todos los intentos con
`BackfillPaymentAttemptSellerAssociations`. El procedimiento falla ante una
cuenta ausente, ambigua o cruzada; no existe backfill implícito hacia la cuenta
activa. Mantener el endpoint/webhook legado únicamente para la asociación
original durante la transición. Si una publicación se detiene, conservar el
esquema y las asociaciones, deshabilitar la creación en configuración, rotar o
reparar secretos, y continuar workers de recuperación y conciliación. No
eliminar asociaciones, versiones de firma ni intentos como rollback; tampoco
volver al token global cuando ya existan intentos con asociación histórica.

Evidencia local coordinada 2026-12-29:

- 66 pruebas focalizadas de asociaciones, secretos, autorización, creación,
  recuperación, webhook y conciliación pasaron contra la implementación.
- API Release, proyecto SQL y reutilización del DACPAC pasaron.
- DACPAC final SHA-256
  `1C855270BF609B6151A079701E17134EAB806F7B066C54AC74C07ED78FF98027`.
- El DeployReport final contra la base LocalDB aislada no informó operaciones
  ni alertas; todas las restricciones revisadas quedaron habilitadas y
  confiables.

## Entorno seguro

- Usar Checkout Pro con **preferencias**, no la variante Orders, y cuentas de
  vendedor y comprador de prueba del mismo país. No usar tarjetas reales.
- El ID de cuenta, el access token y el secreto de firma se administran por
  cuenta vendedora desde la aplicación; no se guardan como configuración global
  ni se incluyen en evidencia, código o control de versiones. La clave pública
  histórica no es necesaria para Checkout Pro.
- En `test`, el cliente conserva `sandbox_init_point` de la preferencia y lo usa
  como URL de checkout; no degrada a `init_point` si falta el URL sandbox.
  `init_point` se usa únicamente en `production`. Esto evita mezclar Checkout Pro
  sandbox con el recorrido normal tras una rotación de credenciales. Una
  preferencia ya persistida no se reinterpreta ni se regenera; los intentos
  afectados deben reproducirse con una preferencia nueva.
- La documentación oficial indica que un token de prueba puede comenzar con
  `APP_USR`; el prefijo no basta para distinguir entornos. Antes de crear
  recursos, verificar con la cuenta autenticada que sea un usuario de prueba
  del país esperado y comprobar en el panel el origen de las credenciales de
  prueba. La etiqueta de cuenta por sí sola no demuestra el entorno del pago.
  La clave pública presente aún no se validó contra el checkout.

## Evidencia obtenida el 2026-12-07

| Comprobación | Resultado |
|---|---|
| `GET /users/me` | HTTP 200; cuenta marcada `test_user` en sitio `MLA`. No se registraron credenciales ni datos de cuenta. |
| `POST /checkout/preferences` | Una preferencia de prueba en ARS respondió HTTP 201; cuenta receptora y `external_reference` coincidieron con los enviados. |
| Checkout de esa preferencia | El usuario informó: «Una de las partes con la que intentás hacer el pago es de prueba». En un intento posterior, el acceso al comprador de prueba mostró «Tuvimos un problema. Por favor, volvé a intentarlo». Aún no se determinó la causa ni se comprobó la restricción de medios combinados. |
| Búsqueda por referencia de esa preferencia | Respuesta exitosa, sin pagos encontrados; no prueba que la preferencia sea incobrable. |
| Búsqueda con referencia nueva y offsets 0, 10000 y 10001 | HTTP 200 con cero resultados en los tres casos. Una búsqueda vacía no demuestra cuál es el límite real de paginación con resultados. |

## Evidencia obtenida el 2026-12-08

- La preferencia seguía vigente y la búsqueda no tenía pagos antes del nuevo
  intento. El usuario informó una compra aprobada con comprador de prueba y
  tarjeta de prueba usando el titular `APRO`.
- La búsqueda por referencia devolvió un pago; la consulta individual confirmó
  cuenta receptora y referencia coincidentes, `approved`/`accredited`, ARS 100
  y `transaction_amount_refunded=0`.
- El recurso respondió `live_mode=true`, pese a que la cuenta vendedora responde
  con etiqueta `test_user`. La consulta del comprador no expuso el campo
  `tags`, por lo que no confirma ni desmiente la etiqueta de prueba. La
  referencia de pagos describe `live_mode` como indicador de producción o
  prueba y asocia `true` a producción. Esta señal contradice el escenario
  esperado de prueba; no afirmar que la operación fuera ficticia ni ejecutar
  reembolsos u otros cobros hasta aclararla con Mercado Pago.
- El usuario no observó una opción de combinar medios en ese recorrido. Una
  sola observación no demuestra una restricción configurada ni una garantía
  para todos los medios y cuentas.
- Más tarde, el usuario confirmó haber comprobado las credenciales de prueba e
  informó que soporte confirmó que el pago anterior era de prueba. Esta
  confirmación es de segunda mano; queda pendiente registrar la explicación
  oficial concreta de `live_mode=true`. Se creó otra preferencia en la misma
  cuenta vendedora de prueba: HTTP 201 y referencia y receptor coincidentes. El
  usuario informó que el botón para pagar estaba deshabilitado y una búsqueda
  posterior no encontró pagos asociados. La búsqueda vacía no prueba que la
  preferencia sea incobrable.

La respuesta de la preferencia no configuró explícitamente una restricción de
medios combinados. La documentación advierte que una compra con dos medios
puede generar varios pagos y requiere conciliar también `merchant_orders`. No
se ha demostrado que el MVP pueda excluir ese flujo.

## Evidencia obtenida el 2026-12-09

- Se corrigieron las claves locales de integración sin registrar sus valores.
  `GET /users/me` respondió HTTP 200 para el sitio `MLA` y la cuenta siguió
  marcada como `test_user`.
- Una preferencia nueva respondió HTTP 201 y quedó disponible inmediatamente
  mediante HTTP 200; su referencia externa coincidió y no estaba expirada. Tanto
  `sandbox_init_point` como `init_point` abrieron el checkout.
- El pago como invitado terminó en un error genérico antes de crear un recurso.
  El login del comprador de prueba también produjo inicialmente un error del
  servidor con almacenamiento de terceros bloqueado en el navegador integrado.
  El recorrido debió completarse en una ventana de incógnito autenticada con el
  comprador de prueba asociado a la aplicación.
- La búsqueda acotada por referencia devolvió un único pago aprobado:
  `approved`/`accredited`, ARS 100, referencia coincidente, receptor coherente
  con la cuenta configurada y `transaction_amount_refunded=0`. Esto valida la
  recuperación básica y la lectura del campo para un pago sin reembolso.
- El pago volvió con `live_mode=true` pese a que `/users/me` identifica la cuenta
  como `test_user`. No cerrar esta discrepancia por inferencia: conservar soporte
  de los datos de prueba y una explicación oficial antes de considerar validado
  el carácter sandbox.
- El checkout autenticado permitió completar un pago de un solo medio, pero el
  recorrido observado no demuestra que los medios combinados estén excluidos.
  Mantener bloqueada la activación hasta obtener evidencia de configuración o
  implementar conciliación de `merchant_orders`.
- Después de cambiar la aplicación de Orders a Preferences se creó otra
  preferencia exclusivamente para sandbox: HTTP 201, no expirada, referencia
  coincidente y cero pagos asociados. Al iniciar sesión con el comprador se
  produjo el error servidor `COW00-PA6HBVSS2HTX`, antes de crear un pago.
  Continuar con `sandbox_init_point`; `init_point` corresponde al recorrido
  normal y no debe usarse como sustituto para validar sandbox. Recrear el
  comprador de prueba asociado a la aplicación y repetir con una preferencia
  nueva.
- Con un comprador nuevo autenticado correctamente se creó y abrió otra
  preferencia usando exclusivamente `sandbox_init_point`. La compra produjo un
  único pago: referencia externa coincidente, `approved`/`accredited`, ARS 100,
  cuenta receptora coincidente y `transaction_amount_refunded=0` presente. Esto
  valida la variante Preferences y el caso sin reembolso mediante sandbox.
  El recurso individual todavía respondió `live_mode=true`; mantener ese dato
  como discrepancia pendiente de explicación oficial, no reinterpretarlo como
  `false`.
- El asistente automatizado de Mercado Pago indicó que `live_mode=true`, por sí
  solo, no demuestra producción en Checkout Pro de prueba y recomendó considerar
  también cuenta de prueba, preferencia y resultado. Esta orientación no sustituye
  una respuesta oficial trazable de soporte. La recomendación de repetir mediante
  `init_point` no agrega evidencia decisiva en este caso: ya se realizó una prueba
  por `init_point` con comprador/vendedor de prueba y también devolvió
  `live_mode=true`. Para T020, conservar ambas ejecuciones, documentar la
  discrepancia como telemetría/campo ambiguo y no usar `live_mode` como señal única
  para clasificar el pago; mantener una referencia oficial o respuesta de soporte
  como pendiente para cerrar formalmente esa pregunta.
- Se intentó un reembolso parcial sandbox de ARS 25 sobre el pago correlacionado.
  La API respondió HTTP 401 `unauthorized` con
  `Unauthorized use of live credentials`. La consulta posterior confirmó que no
  hubo mutación: el pago seguía `approved`/`accredited` y
  `transaction_amount_refunded=0`. El bloqueo es ahora verificable: el token
  cargado permite preferencias y consultas, pero Mercado Pago lo clasifica como
  credencial live al operar reembolsos. Regenerar explícitamente las credenciales
  de la sección **Prueba** de la aplicación Preferences, volver a cargar el
  Access Token local y repetir el escenario con una preferencia y pago nuevos.
- Se actualizó el Access Token local y se repitió el recorrido completo con una
  preferencia nueva por `sandbox_init_point`. El pago quedó aprobado por ARS 100,
  con referencia coincidente y `transaction_amount_refunded=0`. El reembolso
  parcial de ARS 25 volvió a responder HTTP 401 `unauthorized` con
  `Unauthorized use of live credentials`; la lectura posterior confirmó que no
  hubo mutación. Por tanto, cambiar el token no resolvió la clasificación del
  reembolso y el problema no puede validarse desde AuthCraft con las credenciales
  actualmente disponibles.
- Desde la actividad de la cuenta vendedora de prueba se generó manualmente una
  devolución de ARS 25 sobre ese mismo pago. La API consultó posteriormente el
  pago con un único reembolso aprobado de ARS 25, estado `approved`, detalle
  `partially_refunded` y `transaction_amount_refunded=25`. El campo presenta el
  acumulado correctamente; el intento previo por API no cambió el recurso.
- Desde la misma actividad se devolvieron los ARS 75 restantes. El pago pasó a
  `refunded`/`refunded`, `transaction_amount_refunded=100` y presentó dos
  reembolsos aprobados de ARS 25 y ARS 75. Esto confirma el mapeo acumulado para
  pago sin reembolso, parcialmente reembolsado y totalmente reembolsado.
- En una preferencia sandbox de ARS 500 autenticada con comprador de prueba, el
  checkout mostró saldo de Mercado Pago y monto disponible. Permitió elegir otro
  medio, pero no combinar saldo y otro método ni distribuir parcialmente el
  importe: solo un medio seleccionado para el total. No se confirmó el pago.
  Esta evidencia valida la experiencia observada para esa cuenta y checkout;
  conservar como condición que una observación manual no constituye una
  garantía universal contra pagos combinados en todas las configuraciones.
- Se verificó búsqueda con un pago real usando `limit=1000`: HTTP 200, un
  resultado y paginación coherente. `limit=1001` respondió HTTP 500 con código
  interno, no con el error documentado `1000`; no usarlo para inferir que el
  límite máximo sea exactamente 1000. Una ventana de 366 días y otra de más de
  dos años respondieron HTTP 200 por referencia, pese a la documentación que
  exige intervalos menores de 365 días. AuthCraft conserva fragmentación temporal
  preventiva y debe mantenerla aunque el proveedor la acepte en este contexto.
- Soporte Mercado Pago, caso `WCS-63919` del 2026-12-31, confirmó que no publica
  una cuota o ventana contractual fija para este flujo y desaconsejó inducir
  un `429`, pues podría bloquear la aplicación. Recomienda respetar
  `Retry-After` cuando existe, aceptar tanto delta-segundos como fecha HTTP y,
  en ausencia del header, usar backoff exponencial con jitter y reintentos
  limitados. AuthCraft ya implementa ambos formatos, precedencia del header y
  backoff 30-900 segundos con jitter de hasta 20%; Cekide conserva el `429` y
  propaga `Retry-After` sin exponer detalles internos. Las pruebas focalizadas
  cubren ambas formas del encabezado y la cadena completa de propagación.
  Esta política oficial cierra la pregunta operativa de rate limit; no establece
  ni permite inventar una cuota numérica.
- La suite focalizada completa de AuthCraft ejecutó 21 pruebas sobre creación
  idempotente, autorización de servicio, webhook, recuperación, conciliación,
  paginación, estados, reembolsos y cadencia; todas pasaron. Esto cubre el
  comportamiento implementado, pero no reemplaza la observación de límites y
  `Retry-After` impuestos por Mercado Pago a esta cuenta.
- La prueba coordinada por la API real expuso dos incompatibilidades que las
  pruebas simuladas no cubrían: Mercado Pago rechazó fechas ISO con siete
  fracciones (`Invalid date parameter`) y luego devolvió `updated_at` con offset
  `-03:00`, incompatible con las restricciones UTC del esquema. El cliente quedó
  corregido para enviar `yyyy-MM-ddTHH:mm:ss.fffZ` y normalizar fechas recibidas
  con `ToUniversalTime`; se añadieron regresiones HTTP para ambos casos.
- Contra AuthCraft local, la API respondió 401 sin identidad, 201 al crear y 200
  al repetir la misma referencia conservando el UUID. El checkout de esa API se
  pagó y `/verify` recuperó un único `approved`/`accredited` por ARS 100,
  `recoveryStatus=complete`, referencia/cuenta/moneda validadas y
  `transaction_amount_refunded=0`. Dos `/acknowledge` devolvieron 200, persistieron
  una sola fecha/actor/pago y programaron la siguiente recuperación exactamente
  1440 minutos después.
- El DACPAC Release se publicó en `authcraft_development` de LocalDB mediante el
  flujo de reporte/script revisado. Las cuatro tablas de pagos quedaron presentes,
  con 15 constraints de pago habilitadas y confiables. La suite SQL valida dos
  escenarios: transacción del postdeploy y publicación/revisión de esquema;
  ambos pasaron tras actualizar el gate para reconocer los constraints de pago y
  el inventario esperado de 17 tablas.
- La suite focalizada final de pagos ejecutó 23 pruebas, todas correctas.

## Resolución y limitaciones aceptadas de T020

1. Mercado Pago no aportó una explicación oficial concluyente sobre
   `live_mode=true`. La cuenta
   vendedora aparece como `test_user`, el comprador pertenece a las cuentas de
   prueba de la misma aplicación y la referencia correlacionada identifica el
   pago; además, el mismo valor apareció tanto en `init_point` como en
   `sandbox_init_point`. Se acepta la limitación: AuthCraft nunca usa este campo
   para clasificar el entorno ni autorizar producción; credenciales, entorno
   configurado y cuenta autenticada son la fuente de verdad.
2. Completar pagos aprobados de prueba y consultar `/v1/payments/{id}` antes y
   después de reembolsos parcial y total. Comprobar el campo documentado
   `transaction_amount_refunded`, importes, moneda y estados. Si falta o no es
   confiable, verificar una fuente oficial alternativa y su agregación; nunca
   asumir cero.
3. El checkout observado no ofreció dividir el importe entre dos medios. Se
   acepta como evidencia de esta cuenta/configuración, no como garantía
   universal del proveedor. La conciliación conserva todos los resultados y
   bloquea acreditación ante múltiples pagos o discrepancias.
4. No se afirma un máximo contractual de búsqueda. AuthCraft conserva páginas
   de hasta 1000, fragmenta ventanas temporales y evita inferencias a partir de
   respuestas vacías o errores no concluyentes.
5. WCS-63919 cerró la política operativa: respetar `Retry-After` cuando existe,
   aceptar delta-segundos o fecha HTTP y usar backoff exponencial con jitter si
   falta. No se induce tráfico para provocar un `429`.

Estas limitaciones aceptan T020 como investigación suficiente, pero no
autorizan activar cobros. El gate restante sigue siendo T019.

## Referencias oficiales

- [Cuentas de prueba](https://www.mercadopago.com.ar/developers/en/docs/checkout-pro-preferences/test-accounts).
- [Compras y tarjetas de prueba](https://www.mercadopago.com.ar/developers/en/docs/checkout-pro-preferences/integration-test/test-purchases).
- [Creación de preferencias](https://www.mercadopago.com.ar/developers/en/reference/online-payments/checkout-pro-preferences/create-preference/post).
- [Notificaciones y pagos con dos medios](https://www.mercadopago.com.ar/developers/en/docs/checkout-pro-preferences/payment-notifications).
- [Consulta de pago](https://www.mercadopago.com.ar/developers/en/reference/online-payments/checkout-pro-preferences/get-payment/get).
- [Referencia detallada de pagos, incluido `live_mode`](https://www.mercadopago.com.ar/developers/es/reference/online-payments/checkout-api-payments/get-payment/get.md).
- [Búsqueda de pagos](https://www.mercadopago.com.ar/developers/en/reference/online-payments/checkout-pro-preferences/search-payments/get).

## Configuración implementada

La integración está deshabilitada por defecto en los tres entornos. Al habilitarla,
el arranque exige una identidad de servicio exclusiva, una sola cuenta, un tenant
fijo y URLs HTTPS fijas; no acepta tenant, cuenta ni callback aportados por Cekide.

Claves:

| Clave | Fuente |
|---|---|
| `MercadoPago:Enabled` | appsettings; `false` salvo activación revisada |
| `MercadoPago:Environment` | configuración explícita del ambiente (`test`/`production`) |
| `MercadoPago:TenantId` | almacén seguro del ambiente |
| `MercadoPago:ServiceSecret` | user-secrets Development; Key Vault Staging/Production |
| `MercadoPago:ServiceSubject` | configuración segura; identifica al consumidor en auditoría |
| `MercadoPago:NotificationUrl` | URL HTTPS fija del webhook AuthCraft |

Las credenciales de cuenta se configuran con
`PUT /api/tenants/{tenantId}/mercado-pago/account`; se persisten como referencias
de almacén seguro por asociación. La URL de retorno se obtiene de
`SellerAccounts:ReturnUrls` para el tenant y entorno correspondientes.

El secreto de servicio se envía como `X-Payment-Service-Key` solo entre servidores;
el mínimo es de 32 caracteres y se compara en tiempo fijo. Rotarlo requiere
coordinar el secreto de Cekide dentro de la misma ventana y volver a ejecutar las
pruebas de autorización.

## Operación y monitoreo

- El worker persiste `next_recovery_at`, el comienzo de falla y el contador de
  reintentos. Consulta cada 30 segundos durante 15 minutos, luego cada 5 minutos;
  después de `/acknowledge`, cada 24 horas.
- El backoff es 30, 60, 120, 240, 480 y 900 segundos. Un `Retry-After` mayor manda
  y puede superar 15 minutos. La cuenta/entorno usa una serialización local
  compartida por intentos y el worker no interpreta errores como búsquedas vacías.
- `last_coverage_error` conserva evidencia de ventanas incompletas, datos ausentes,
  recursos inaccesibles, demora superior a 15 minutos y pérdida próxima/efectiva
  de cobertura. Debe alertarse desde logs/observabilidad y abrir la incidencia
  deduplicada correspondiente en el consumidor.
- `last_verified_at` solo se actualiza con `complete`. Un webhook aislado, una
  página parcial o una falla conservan el valor anterior y publican
  `incomplete`/`failed`.
- Las notificaciones firmadas se persisten antes del `200`; el procesador consulta
  el recurso oficial con la credencial de la cuenta. Fallas quedan pendientes con
  error para reintento. No se registran credenciales ni payloads secretos.

## Investigación de `creation_unknown`

Nunca reenviar la preferencia por una búsqueda vacía ni por un timeout. La búsqueda
por `external_reference` ocurre antes de decidir; si no hay evidencia concluyente,
el intento permanece bloqueado en `creation_unknown`. Investigar correlación de
cuenta, referencia, monto, moneda, hora y logs sanitizados. Mantener el intento,
los IDs conocidos y su evidencia hasta una revisión efectiva; `/release` no existe.

## Validación mínima y activación controlada

La salida permanece bloqueada hasta que los tres repositorios estén coordinados,
el SQL haya sido revisado y Mercado Pago demuestre, en sandbox autorizado:

1. `transaction_amount_refunded` para sin reembolso, parcial y total;
2. exclusión efectiva de pagos combinados o diseño de conciliación de órdenes;
3. límite de offset/filas con resultados reales y fragmentación funcional;
4. límites de cuenta, `429`/`Retry-After` y cadencia 30 s/5 min/día;
5. la identidad de prueba y significado operativo de `live_mode`.

No ejecutar migración contra una base compartida o productiva desde este documento.
Generar DeployReport y SQL, inspeccionar destino, hashes, `WAITFOR`, restricciones
confiables y cambios exactos. Para prueba local, usar solamente una instancia y base
explícitamente aisladas. La aplicación no crea ni modifica el esquema al arrancar.
