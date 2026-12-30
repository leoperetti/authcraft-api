# Copilot Instructions

## Directrices del proyecto
- El usuario prefiere nombres de columnas SQL en minúsculas con snake_case, por ejemplo segunda palabra separada con _.
- El usuario prefiere que los valores usados para validar base de datos (connection string y expected server/name) provengan de una misma fuente de configuración para evitar desalineaciones.

## Nombre de variables
- Regla de estilo: usar nombres de variables semánticos y descriptivos.
- Evitar variables de una sola letra (u, r, c, x, etc.), salvo contadores triviales en bucles muy cortos.
- Preferir nombres como user, role, claim, users, userRoles, currentUserId, etc., según el contexto.