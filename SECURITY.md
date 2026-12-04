# Seguridad

## Informar de una vulnerabilidad

No abras una issue pública. Usa el aviso privado de GitHub: pestaña **Security** del repositorio, **Report a
vulnerability**. Cuenta qué versión o commit, cómo reproducirlo y qué impacto tiene. Responderemos en cuanto podamos y te
avisaremos cuando haya corrección publicada.

## Versiones con soporte

Solo la última versión publicada y la rama `master` reciben correcciones de seguridad.

## Alcance

- La plataforma (`src/`), las herramientas (`tools/`), la plantilla y la configuración de despliegue (`Dockerfile`,
  `docker-compose.yml`, `deploy/`) están dentro.
- Las extensiones corren con plena confianza dentro del proceso y solo las sube el personal de la instancia: que una
  extensión maliciosa instalada por un administrador pueda hacer daño es el modelo previsto, no una vulnerabilidad. La
  inspección del IL al validar es una red de seguridad. Ver [docs/seguridad.md](docs/seguridad.md).
- Cómo endurecer una instancia (dirección pública, proxies, verificación en dos pasos, copias) está en
  [docs/autoalojamiento.md](docs/autoalojamiento.md) y [docs/seguridad.md](docs/seguridad.md).
