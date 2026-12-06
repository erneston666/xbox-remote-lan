# Guía para portar Xbox Remote LAN a Windows

El port experimental está en el repositorio. Para continuar desde el estado actual, consulta la [entrega de Windows](windows-handoff.md) y las [instrucciones de compilación](../windows/README.md).

El objetivo es una app de escritorio nativa de Windows para jugar en una Xbox Series S propia desde la misma red. El cliente de macOS 0.1.3, en el commit `9fe5a3a`, es la referencia de comportamiento y protocolo. Añade el proyecto de Windows en `windows/` dentro del mismo repositorio y conserva el cliente de macOS.

## Para empezar en el PC

Clona el repositorio y abre esa carpeta en Codex.

```powershell
git clone https://github.com/erneston666/xbox-remote-lan.git
cd xbox-remote-lan
```

Pega este encargo en Codex.

```text
Implementa Xbox Remote LAN nativo para Windows, en windows/ dentro de este repositorio. Lee primero docs/windows-port.md y usa la versión de macOS como referencia de protocolo, comportamiento y pruebas. Quiero vincular mi cuenta Microsoft, elegir mi Xbox Series S o introducir su IPv4 privada, jugar por LAN con el mando Xbox Series X|S por Bluetooth, ver ping y tráfico, ejecutar el test de velocidad y cambiar entre 720p, 1080p y 1440p. Deja máxima resolución como preferencia inicial y permite a la Xbox adaptar el bitrate. Verifica el transporte directo y la imagen real en mi consola antes de dar por lista esa parte. Conserva macOS, documenta cómo compilar y ejecuta las pruebas disponibles en este PC.
```

Para la prueba física, usa la IP que muestra la configuración de red de la Xbox en ese momento. Guárdala como preferencia local del cliente Windows.

## Lo comprobado en macOS

- **Conexión real.** Se vinculó una cuenta Microsoft, se listó la Series S y se reprodujo el juego en el Mac por la IPv4 privada de la consola. Se verificó la ruta directa en las estadísticas de WebRTC.
- **Resolución real.** La sesión de referencia recibió `1920 × 1080`. Tras cambiar a Máxima con el vídeo activo, la Xbox entregó `2560 × 1440` y se vio el juego. En ese momento el tráfico de bajada rondaba 26–29 Mb/s y el ping de WebRTC era de unos 5 ms. Son medidas de esa sesión.
- **Fallo al arrancar.** Hubo intentos en los que Xbox aceptó la solicitud y permaneció en `Provisioning`, con ping local disponible y sin llegar a negociar vídeo. La recuperación verificada fue conectar con 1080p y subir a 1440p durante el juego. La causa exacta de la demora y la fiabilidad del arranque directo en máxima resolución siguen pendientes de verificar.
- **Audio y mando con pantalla negra.** En una prueba posterior, la ruta LAN permaneció activa y el mando siguió funcionando en el televisor, pero WebRTC no registró vídeo nuevo, ni siquiera al abrir la guía de Xbox. Cerrar la app, cambiar resolución y pedir fotogramas completos no devolvieron la imagen. Reiniciar la Xbox y reconectar con la misma compilación sí devolvió el vídeo. Sirve para distinguir una sesión con vídeo ausente de un fallo al renderizar fotogramas que ya llegaron. [VideoRecovery.swift](../Sources/RemotePlay/VideoRecovery.swift)
- **Límite sin Internet.** La implementación abre cada sesión mediante los servicios de Xbox. Tras negociar, el juego viaja por LAN. Está pendiente probar si se mantiene una partida al cortar Internet y si la consola admite iniciar una sesión completamente local después de vincularla.
- **Pruebas.** Pasaron 12 pruebas automatizadas de macOS en esa revisión. Las pruebas del test de velocidad cubren los cálculos y los cambios de ruta con datos de ejemplo. La prueba completa de ese botón con la Xbox física sigue pendiente de registrar, al igual que una prueba específica de mandos que cubra todos los botones y la reconexión Bluetooth.

## Comportamiento que debe llevar Windows

- Ventana nativa en español. Muestra las consolas de la cuenta, la Xbox seleccionada, un campo opcional de IPv4, **Conectar**, **Test de velocidad** y **Cerrar sesión**. Recuerda la consola y su IP manual por separado.
- Si el usuario deja vacía la IP, prueba las direcciones privadas anunciadas por Xbox. Si escribe una, fija la ruta a esa dirección y muéstrala al confirmar la conexión.
- En partida, muestra el juego con audio, **Salir de la sesión**, el selector de resolución, la resolución recibida, el ping y el tráfico de bajada y subida. Admite cambiar la resolución durante el juego.
- Inicializa cada nueva conexión con **Máxima · 1440p** como preferencia. Permite elegir 1080p o 720p antes de conectar. Usa las etiquetas de protocolo `1440`, `1080HQ` y `720HQ`. La Xbox adapta el bitrate a la escena y al enlace. Conserva la negociación sin agregar un techo de bitrate al SDP.
- El test abre una sesión si hace falta, espera a recibir vídeo y mide unos 10 segundos del tráfico real. Muestra media de bajada y subida, pico de bajada y ping medio. Si WebRTC da una estimación de capacidad de bajada, etiquétala por separado. El resultado depende de la escena y puede quedar por debajo de la capacidad total de la LAN.
- Usa un mando Xbox Series X|S emparejado por Bluetooth con el PC. Envía controles únicamente durante la partida activa. Envía un estado neutro si se pierde el foco, se abre un diálogo o se desconecta el mando, para que la Xbox libere los botones que estaban presionados.

## Migración por etapas

### 1. Comprobar el motor multimedia de Windows

Empieza por un cliente pequeño que reciba una sesión real de la Series S a 1080p por la LAN. Comprueba que el motor WebRTC que elijas pueda obtener SDP e ICE, crear canales de datos ordenados con mensajes binarios, recibir H.264 y Opus, renderizar vídeo y consultar el par ICE elegido y las estadísticas de RTP. Haz la prueba con el hardware y la arquitectura del PC antes de acoplar el motor a toda la interfaz. El `.xcframework` de macOS es un binario para plataformas de Apple.

C# con WPF es un punto de partida para la interfaz. Mantén el transporte separado de las vistas y usa un renderizador nativo que pueda mantener el ritmo del vídeo. Documenta el SDK y las dependencias que funcionen en ese PC, con sus licencias. [WPF en Microsoft Learn](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/overview/)

### 2. Portar la cuenta y la sesión

1. Usa el flujo de código de dispositivo para que la persona se autentique en el sitio de Microsoft. Porta la renovación, el intercambio Xbox Live y XSTS, y el token de `xhome` desde el código Swift.
2. Guarda los tokens con protección del usuario de Windows, por ejemplo DPAPI con alcance `CurrentUser`. Mantén las preferencias y la caché de consolas aparte. Haz la restauración y las llamadas de red fuera del hilo de la interfaz y borra el estado al cerrar sesión. En macOS, una comprobación del Llavero tras recompilar llegó a bloquear la ventana hasta que el usuario respondió. Mover esa lectura a segundo plano permitió mostrar el estado de inicio. [ProtectedData en Microsoft Learn](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.protecteddata)
3. Usa el listado de consolas de Xbox, con el respaldo SmartGlass del cliente actual cuando devuelva una lista vacía. Conserva la diferencia entre un listado vacío y un error de red o de autenticación.
4. Abre la sesión `xhome` con el perfil fijo `windows` y dimensiones nominales de 1920 × 1080. La resolución del vídeo se solicita por el canal de control, separada del perfil de la sesión. Valida el destino HTTPS de Xbox y la ruta de sesión recibida antes de enviar credenciales. [DeviceInfo.swift](../Sources/Upstream/DeviceInfo.swift) · [SessionAPI.swift](../Sources/Upstream/SessionAPI.swift)
5. Sigue la máquina de estados de Xbox. Si indica `ReadyToConnect`, envía una vez el token de transferencia. Cuando indique `Provisioned`, consulta la configuración, envía el primer keepalive y negocia SDP e ICE. El cliente repite el keepalive cada 30 segundos. Al cancelar o salir, cierra los canales, el transporte y la sesión en Xbox. Si la petición de apertura termina después de cancelar, elimina la sesión que haya llegado a crear.
6. Muestra la etapa de fallo. Distingue inicio de sesión, preparación de la consola, negociación de la ruta LAN y vídeo. Un ping correcto confirma alcance IP. Xbox puede seguir sin preparar una sesión, y una ruta ICE puede estar elegida antes de recibir fotogramas. Registra transiciones y códigos de diagnóstico breves, sin guardar tokens, códigos de vinculación ni respuestas completas.

### 3. Verificar la ruta LAN, el vídeo y el mando

- Admite IPv4 privada canónica de los rangos 10/8, 172.16/12 y 192.168/16. Filtra a candidatos UDP directos, incluidos los que aparezcan dentro de SDP. Para una IP manual, usa los puertos de host anunciados y el candidato de respaldo UDP 9002. [LANRoute.swift](../Sources/LAN/LANRoute.swift)
- En los datos de WebRTC, sigue `selectedCandidatePairId` hasta el candidato remoto. Verifica su dirección privada y su tipo directo `host` o `prflx`. Cuando la IP es manual, exige que coincida. Muestra el juego después de verificar esa ruta y suspéndelo si la pierde. Conserva una sesión LAN sin servidor TURN.
- Porta el saludo y las transacciones de `message`, la autorización de `control`, los informes de `input` y la negociación de `chat`, usando los formatos binarios del cliente Swift. Los mensajes JSON de esos canales se envían como UTF-8 dentro de tramas binarias. Envía la autorización y registra el mando cuando `control` esté abierto y llegue `HandshakeAck`. Envía los metadatos de entrada una vez que también abra `input`. Recibe audio y vídeo como `recvOnly`. [RemotePeer.swift](../Sources/RemotePlay/RemotePeer.swift) · [Channels.swift](../Sources/Upstream/Channels.swift)
- Empareja y lee el mando mediante una API nativa, por ejemplo `Windows.Gaming.Input.Gamepad`. Valida en hardware la zona muerta, los ejes, los gatillos y botones. Conserva la representación y el orden de bytes de los informes del cliente Swift. [Gamepad en Microsoft Learn](https://learn.microsoft.com/en-us/uwp/api/windows.gaming.input.gamepad)
- Lee las dimensiones de los fotogramas del RTP entrante para mostrar la resolución real. Comprueba el cambio 1080p → 1440p dentro de una sesión. Si el inicio en Máxima vuelve a quedarse en preparación, prueba el inicio a 1080p y la subida posterior que funcionaron en el Mac. Documenta el resultado de ambas variantes.

### 4. Portar las mediciones y preparar la entrega

Para el ping previo a la partida, usa ICMP en Windows, por ejemplo `Ping.SendPingAsync`. En partida, usa el RTT del par ICE cuando esté disponible y convierte segundos a milisegundos. Calcula bits por segundo como `8 × (bytes actuales − bytes anteriores) / segundos transcurridos`, con un reloj monotónico. Lee los contadores del par seleccionado y usa los del transporte cuando falten. Descarta intervalos inválidos y reinicia la línea base si cambia el par o retroceden los contadores. Muestra los datos ausentes como no disponibles. [Ping en Microsoft Learn](https://learn.microsoft.com/en-us/dotnet/api/system.net.networkinformation.ping.sendpingasync) · [Estadísticas WebRTC](https://www.w3.org/TR/webrtc-stats/)

Para el test de velocidad, usa la diferencia entre los contadores iniciales y finales para la media. Usa la mayor tasa entre muestras como pico. Cancela la medición si cae la sesión, cambia la ruta o se reinician los contadores. Conserva la capacidad estimada de WebRTC como un valor opcional distinto del tráfico medido.

Entrega el código y la solución de Windows, instrucciones reproducibles para compilar y ejecutar, y una compilación de prueba para la arquitectura que validaste. Incluye un registro breve de lo probado con la Xbox y los avisos de licencia. [Licencia del proyecto](../LICENSE) · [Licencias de terceros](../Licenses/)

## Mapa del código de referencia

| Parte | Archivos de macOS |
| --- | --- |
| Cuenta, OAuth y lista de consolas | [XboxAccount](../Sources/Account/XboxAccount.swift), [MicrosoftAuth](../Sources/Upstream/MicrosoftAuth.swift), [XboxAuth](../Sources/Upstream/XboxAuth.swift), [ConsoleAPI](../Sources/Upstream/ConsoleAPI.swift) |
| Apertura, espera, señalización y cierre | [DeviceInfo](../Sources/Upstream/DeviceInfo.swift), [SessionAPI](../Sources/Upstream/SessionAPI.swift), [RemoteSession](../Sources/RemotePlay/RemoteSession.swift) |
| Transporte y reglas LAN | [RemotePeer](../Sources/RemotePlay/RemotePeer.swift), [LANRoute](../Sources/LAN/LANRoute.swift) |
| Protocolo, resolución y mando | [Channels](../Sources/Upstream/Channels.swift), [InputPacket](../Sources/Upstream/InputPacket.swift), [StreamResolution](../Sources/RemotePlay/StreamResolution.swift), [ControllerInput](../Sources/RemotePlay/ControllerInput.swift) |
| Métricas y test de velocidad | [PingProbe](../Sources/LAN/PingProbe.swift), [LinkSample](../Sources/RemotePlay/LinkSample.swift), [LANSpeedTest](../Sources/RemotePlay/LANSpeedTest.swift) |
| Interfaz y reproducción | [ConnectionView](../Sources/App/ConnectionView.swift), [ConnectionModel](../Sources/App/ConnectionModel.swift), [PlayView](../Sources/App/PlayView.swift), [StreamOptionsView](../Sources/App/StreamOptionsView.swift), [VideoSurface](../Sources/App/VideoSurface.swift) |
| Casos de prueba | [LANRouteTests](../Tests/LANRouteTests.swift), [LANSpeedTestTests](../Tests/LANSpeedTestTests.swift) |

## Pruebas de aceptación en el PC

| Prueba | Resultado esperado |
| --- | --- |
| Vincular, cerrar y volver a abrir | La cuenta y la consola reaparecen. La vinculación se puede cancelar y los tokens se pueden borrar cerrando sesión. |
| Conectar con y sin IP manual | Hay imagen y audio por una ruta LAN verificada. Con IP manual, la dirección seleccionada coincide. |
| IP incorrecta, pública o consola ausente | La interfaz indica el problema en la etapa correcta. El ping por sí solo no habilita el juego. |
| Mando Xbox por Bluetooth | Funcionan botones, sticks y gatillos. Al perder foco o desconectar, la consola recibe controles neutros. |
| Resoluciones | Máxima se selecciona al comenzar. Se puede pedir 720p, 1080p y 1440p. La resolución recibida se distingue de la solicitada. |
| Test de velocidad | La prueba desde la lista abre sesión. En partida dura unos 10 segundos y muestra tráfico coherente. El cambio de ruta invalida la medición. |
| Salir y volver a conectar | La sesión se cierra y se puede entrar de nuevo. Un fallo de preparación muestra un mensaje distinto de un fallo de ruta o de imagen. |
| Corte de Internet con LAN activa | Registrar por separado si continúa una partida abierta y si se puede abrir una nueva. Documentar lo observado sin prometer funcionamiento sin Internet. |

Porta las pruebas automáticas existentes y añade una comparación de bytes para un informe de mando representativo. Para la validación física, anota la versión de Windows, la arquitectura, la versión de la Xbox, la ruta de red y la resolución recibida. Usa resultados sintéticos o datos anónimos en el repositorio público.
