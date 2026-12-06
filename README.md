# Xbox Remote LAN

Cliente nativo de macOS para jugar en remoto desde tu propia Xbox Series S. Muestra las consolas vinculadas a tu cuenta, acepta una IPv4 privada manual y usa un mando inalámbrico de Xbox Series X|S conectado al Mac por Bluetooth.

Esta versión es una alfa. Usa Internet para iniciar sesión en Microsoft y abrir cada sesión de Remote Play con Xbox. Antes de mostrar el juego, verifica que WebRTC haya seleccionado una ruta directa por la LAN. El inicio de una sesión sin Internet y la continuidad tras cortar Internet están pendientes de validar en una Series S física.

El cliente experimental para Windows está en [windows/](windows/README.md). La [entrega para la próxima sesión](docs/windows-handoff.md) recoge las pruebas y los problemas abiertos de vídeo, mando y DLSS 5.

## Preparar la consola y el Mac

1. En la Xbox, abre **Configuración → Dispositivos y conexiones → Funciones remotas** y activa las funciones remotas.
2. Conecta la Xbox y el Mac a la misma red. Empareja el mando en **Ajustes del Sistema → Bluetooth** en el Mac.
3. Abre Xbox Remote LAN e inicia sesión con tu cuenta de Microsoft en la ventana del navegador que abre la app. Selecciona tu Xbox y pulsa **Conectar**.
4. Si la app no encuentra una ruta, escribe la IPv4 privada que aparece en la configuración de red de la Xbox. Las direcciones admitidas pertenecen a los rangos privados 10/8, 172.16/12 y 192.168/16. Si macOS pregunta por el acceso a la red local, permítelo para usar Remote Play.

Al indicar una IP manual, la app muestra el ping ICMP de la consola. Durante la partida, la barra superior muestra la IP de la ruta LAN verificada, la latencia de WebRTC y el tráfico real recibido y enviado. El mando se activa cuando la ventana del juego está en primer plano.

Si dejan de llegar fotogramas durante una sesión, la app pide a la Xbox que vuelva a enviar un fotograma completo. **Recuperar imagen** permite repetir la solicitud y anunciar de nuevo la resolución desde la misma sesión.

Cada sesión empieza con **Máxima · 1440p** si no eliges otra resolución. Puedes seleccionar **1080p** o **720p** antes de conectar o durante la partida. La app pide los perfiles de mayor calidad disponibles para cada opción y no impone un límite de bitrate. La Xbox ajusta el flujo a la escena y al enlace. La barra muestra la resolución realmente recibida.

**Test de velocidad** abre una sesión si hace falta y mide unos 10 segundos del flujo entre la Xbox y el Mac. Muestra la velocidad media de bajada y subida, el pico de bajada y el ping medio. Si WebRTC ofrece una estimación de capacidad de bajada, aparece por separado. El test usa el tráfico de la partida como muestra, por lo que el resultado varía con la escena y puede quedar por debajo de la capacidad total de la red.

## Compilar

Se necesita un Mac con macOS 15 o posterior y Xcode con un SDK compatible. Xcode descarga WebRTC al resolver las dependencias por primera vez.

```sh
xcodebuild -project XboxRemoteLAN.xcodeproj -scheme XboxRemoteLAN -configuration Release -derivedDataPath build build
open "build/Build/Products/Release/Xbox Remote LAN.app"
```

Para ejecutar las pruebas de rutas LAN y validación de la sesión:

```sh
xcodebuild -project XboxRemoteLAN.xcodeproj -scheme XboxRemoteLAN -destination "platform=macOS" -derivedDataPath build test
```

El proyecto de Xcode está incluido. Si cambias la lista de archivos o los ajustes en `project.yml`, vuelve a generarlo con `xcodegen generate`.

## Validación con una Xbox física

| Caso | Qué comprobar |
| --- | --- |
| Inicio con Internet | Selecciona la Xbox vinculada, conecta y comprueba imagen, sonido y el mando. Busca la IP de la Xbox en la barra de la partida. |
| IP manual | Cierra la sesión, indica la IPv4 privada de la consola y conecta. Debe coincidir con la IP que muestra la barra. |
| Internet cortado durante la partida | Corta Internet en el router sin apagar la LAN y comprueba si se mantienen la imagen, el sonido y el mando. |
| Inicio sin Internet | Con Internet todavía cortado, cierra la app e intenta abrir una sesión nueva. Repite tras reiniciar la consola. El cliente actual requiere los servicios de Xbox para abrir la sesión. |

## Versión de Windows

La [guía para portar Xbox Remote LAN a Windows](docs/windows-port.md) reúne los requisitos, lo verificado en la Series S y un encargo listo para abrir el repositorio en Codex desde un PC.

## Licencia y créditos

Código propio bajo [MIT](LICENSE). La autenticación, la señalización y los formatos de los canales derivan de [iGreenLight](https://github.com/andreencar/iGreenLight/tree/2eeb7bda05883bb8ae00dc73932c73f8e79b725c), que a su vez se basa en [Greenlight](https://github.com/unknownskl/greenlight). Consulta los [avisos de licencias](Licenses) para las dependencias. El transporte usa [WebRTC](https://github.com/stasel/WebRTC).

Xbox Remote LAN es un proyecto independiente. Xbox es una marca de Microsoft.
