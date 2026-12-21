# Contenedor por entorno

[English](../hosting.md) · **Español**

Opcional (08/12/2026). Por defecto todos los entornos se ejecutan dentro del único proceso de DotFoundry, que es lo que
necesita una empresa que aloja su propia instancia. Una instancia que vende entornos a otras organizaciones (un SaaS)
puede en cambio ejecutar cada entorno, o solo algunos, en su **propio contenedor**: un entorno muy cargado o con problemas
tiene entonces sus propios límites de CPU y memoria, se puede detener cuando nadie lo usa y se puede mover sin tocar el
resto. Para una instancia que no lo configura no cambia nada.

## Cómo funciona

La misma imagen se ejecuta con dos papeles:

- **Instancia principal** (el proceso de siempre, también llamado gateway): inicio de sesión, el centro de administración,
  el aprovisionamiento, los entornos que siguen en proceso y un proxy inverso (YARP) para los demás.
- **Contenedor de entorno** (worker): la misma imagen arrancada con `DotFoundry__Hosting__Environment=<nombre>`. Solo carga
  ese entorno, guarda sus trabajos de Hangfire en la base de datos de ese entorno (esquema `hangfire`) y ejecuta todas las
  colas salvo `environments`, que es de la instancia principal.

Cada entorno tiene un campo **Alojamiento** (`dotfoundry_control.environment.hosting`): `InProcess` (por defecto) o
`Container`. Una instancia puede mezclar ambos y mover los entornos de uno en uno.

```
navegador ──► instancia principal ──┬─► /admin, /account, entornos en proceso (como siempre)
                                    └─► /{organización}/{entorno}/… de un entorno en contenedor
                                           └─► http://dotfoundry-env-{entorno}:8080 (YARP: páginas, circuito, WebSockets, API, archivos)
```

Una petición a `/{organización}/{entorno}/…` de un entorno en contenedor:

1. Cuenta para las peticiones por minuto del entorno cuando las [cuotas](quotas.md) están activadas (429, `DF0423`).
2. Arranca el contenedor si está detenido y espera a que responda `/alive` (`DotFoundry:Hosting:StartTimeout`, 90 s); si
   no responde, 503 con `Retry-After` (`DF0442`).
3. Se reenvía con `X-Forwarded-For/Proto/Host`; el contenedor se fía de ellas porque está en una red privada.

El circuito de Blazor es un WebSocket a través de la instancia principal, así que una pestaña abierta mantiene despierto su
entorno.

### Dormir y despertar

Una vez por minuto la instancia principal (`ContainerSleeper`):

- detiene un entorno en contenedor que no está **siempre encendido** tras `IdleMinutes` sin peticiones (30 por defecto; el
  valor del plan cuando hay cuotas) y sin ninguna petición en curso;
- arranca un entorno siempre encendido que no está en marcha, y cualquier entorno con una entrada de la cola de trabajos
  lista que vence en los dos minutos siguientes, para que los trabajos programados se ejecuten aunque nadie lo use.

**Siempre encendido** es un campo del entorno; vacío significa que los entornos de producción están siempre encendidos y los
sandbox duermen.

### Niveles

Un **nivel de entorno** (`dotfoundry_control.environment_tier`, página *Niveles de entorno* del centro de administración)
fija las conexiones a la base de datos y los trabajos en paralelo y, en un contenedor, la CPU (núcleos) y la memoria (MB).
Un entorno sin nivel usa los valores por defecto de la instancia. Un contenedor toma un nivel nuevo cuando se vuelve a
crear, lo que ocurre justo después del cambio. En proceso, el pool de conexiones lo toma la próxima vez que se carga el
entorno.

### Mover un entorno

El personal de la plataforma usa **Mover a su propio contenedor** y **Mover a la instancia principal** en la ficha o la
lista del entorno (`DF0445` para cualquier otro o para un entorno que no está activo). El movimiento es un trabajo de la
cola `environments`:

- A un contenedor: el entorno se descarga de la instancia principal y su contenedor arranca con la siguiente petición.
- De vuelta: se elimina el contenedor y el entorno se carga en proceso.

Las sesiones abiertas se reconectan. Al crear y copiar un entorno también se puede elegir su alojamiento; un entorno en
contenedor se prepara en proceso (base de datos, esquema, primera empresa) y después se entrega a su contenedor. Una copia
empieza sin los trabajos de Hangfire en cola del origen. Borrar un entorno elimina su contenedor.

## Proveedor Docker

El único proveedor por ahora (`DotFoundry:Hosting:Provider=Docker`), para Docker Compose y Coolify. La instancia principal
habla con la API de Docker Engine, preferiblemente a través de un proxy del socket que solo permite operaciones con
contenedores (`deploy/docker-compose.containers.yml` añade uno). Cada contenedor de entorno:

- copia el **contenedor plantilla** (por defecto el propio contenedor de la instancia principal, que encuentra por su nombre
  de host): su imagen, variables de entorno, volúmenes (`dotfoundry-keys`, `dotfoundry-files`) y una red, pero **no sus
  etiquetas**, para que el proxy público (Traefik en Coolify, Caddy) nunca le envíe el dominio, ni el socket de Docker;
- **no** recibe los secretos que no necesita (21/12/2026): `DOTFOUNDRY_ADMIN_*`, `POSTGRES_*`, `PGPASSWORD`,
  `PGPASSFILE`, `PGSERVICEFILE`, los `DotFoundry__Hosting__*` de la instancia principal y los prefijos que se listen en
  `DotFoundry__Hosting__Docker__WithheldVariables__0…`; su cadena de conexión es la del rol de la plataforma
  (`<usuario>_app`, ver [seguridad](security.md#aislamiento-de-los-entornos)), nunca la del superusuario configurado;
- monta las claves de Data Protection **en solo lectura** y no crea claves: solo las escribe la instancia principal;
- nunca se une a una red desde la que se llega a la API de Docker: toma la primera red de la plantilla cuya subred no
  contiene la dirección de `DotFoundry__Hosting__Docker__Endpoint`, y no arranca (`DF0634`) si no hay ninguna o si la
  red configurada es una de ellas. Quien llega a un proxy del socket que permite `POST` sobre contenedores puede arrancar
  un contenedor privilegiado y adueñarse del servidor, así que `deploy/docker-compose.containers.yml` pone el proxy en
  una red propia (`docker-api`, interna) a la que solo se une la instancia principal;
- se llama `dotfoundry-env-{entorno}`, escucha en el puerto 8080 y se le llega por ese nombre en la red compartida;
- recibe `DotFoundry__Hosting__Environment`, `__Database`, `__ParallelJobs` y, con un nivel,
  `DotFoundry__EnvironmentMaxPoolSize` y los límites de CPU (`NanoCpus`) y memoria;
- lleva una etiqueta con la imagen con la que se creó y se vuelve a crear cuando la instancia principal ejecuta una imagen
  más nueva.

Con `DotFoundry:Hosting:Docker:Image` los contenedores usan en cambio una imagen de un registro (que se descarga si falta),
como la que el workflow de publicación sube a `ghcr.io/<owner>/dotfoundry:<versión>`.

## Configuración

| Variable | Por defecto | Para qué |
| --- | --- | --- |
| `DotFoundry__Hosting__Provider` | `None` | `Docker` permite a la instancia principal arrancar contenedores de entorno |
| `DotFoundry__Hosting__NewEnvironments` | `InProcess` | Dónde se ejecutan los entornos nuevos si el centro de administración no dice otra cosa |
| `DotFoundry__Hosting__IdleMinutes` | `30` | Minutos sin peticiones antes de detener un entorno en contenedor que no está siempre encendido |
| `DotFoundry__Hosting__StartTimeout` | `00:01:30` | Cuánto espera una petición a que arranque un contenedor |
| `DotFoundry__Hosting__Docker__Endpoint` | `unix:///var/run/docker.sock` | API de Docker Engine: el socket montado o `http://docker-proxy:2375` |
| `DotFoundry__Hosting__Docker__Template` | (este contenedor) | Contenedor cuya imagen, variables, volúmenes y red se copian |
| `DotFoundry__Hosting__Docker__Image` | (la de la plantilla) | Imagen de los contenedores de entorno |
| `DotFoundry__Hosting__Docker__Network` | (la primera de la plantilla sin la API de Docker) | Red a la que se unen los contenedores de entorno; se rechaza si llega a la API de Docker (`DF0634`) |
| `DotFoundry__Hosting__Docker__WithheldVariables__0…` | (ninguna) | Prefijos de más variables que los contenedores de entorno no copian (un secreto que solo usa la instancia principal) |
| `DotFoundry__Hosting__Docker__ContainerPrefix`, `__Port` | `dotfoundry-env-`, `8080` | Nombres y puerto de los contenedores |
| `DotFoundry__Hosting__Environment`, `__Database`, `__ParallelJobs` | (las pone la instancia principal) | Convierten un proceso en el contenedor de un entorno; nunca se ponen a mano en la instancia principal |

## Límites actuales

- **Plano de control compartido** (08/12/2026). Un contenedor de entorno sigue conectándose a la base de datos de control
  (`dotfoundry_control`, `dotfoundry_security`) como el rol de la plataforma y lee el volumen de claves de la instancia
  principal, así que las cookies, los tokens de la API, los usuarios y los permisos funcionan igual. Ese rol aún llega a
  todas las bases de entorno (es miembro de todos los roles de entorno): el código de las extensiones solo llega a la
  suya por la conexión del entorno, pero un proceso de contenedor comprometido todavía no queda encerrado en su entorno. Aislarlo (una API interna y un principal
  firmado de vida corta en lugar de la base de datos de control, sus propias claves de Data Protection) es el siguiente
  paso, junto con el trabajo de aislamiento de entornos.
- Una réplica por contenedor de entorno; a cada una le aplican los [límites de instancia única](security.md#límites-de-una-sola-instancia).
- Solo Docker. Los proveedores de Azure Container Apps y Kubernetes están previstos como paquetes aparte.
- Un entorno en contenedor con correo o webhooks pendientes, pero sin entradas en la cola de trabajos, espera a que la
  siguiente petición lo despierte.

## Errores (`DF0440`–`DF0449`)

`HostingErrors` (`src/DotFoundry.Runtime/Hosting/HostingOptions.cs`); la lista está en [errors.md](errors.md#contenedor-por-entorno-df0440df0449).

## Pruebas

`ContainerHostingTests`: las peticiones del proveedor Docker contra una API de Docker en memoria (copia de la plantilla,
etiquetas, límites del nivel, recreación tras una actualización, descarga de la imagen), entornos creados en un
contenedor, movidos y borrados, el worker que solo carga su entorno, y despertar por trabajos que vencen y dormir por
inactividad.
