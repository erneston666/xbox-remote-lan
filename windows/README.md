# Xbox Remote LAN para Windows

Cliente de escritorio C# y WPF. Usa Microsoft Edge WebView2 para WebRTC, vídeo y audio. La cuenta, el mando, la sesión, la validación LAN y las mediciones se gestionan en C#.

**Estado al 6 de diciembre de 2026.** La última prueba con la Xbox física se quedó sin imagen. El mando de Windows funciona en el menú de Xbox y deja de responder dentro del juego. En el Mac funciona. DLSS 5 procesó un fotograma sintético en la GPU y sigue pendiente para vídeo en vivo. Consulta la [entrega de Windows](../docs/windows-handoff.md) para retomar las pruebas.

## Compilar y ejecutar

Requiere .NET SDK 10 para compilar. Para ejecutar el paquete x64, instala .NET Desktop Runtime 10 x64 y Microsoft Edge WebView2 Runtime. Desde la raíz del repositorio:

```powershell
dotnet build windows/XboxRemoteLAN.sln -c Release
dotnet run --project windows/Tests -c Release
dotnet publish windows/App -c Release --no-self-contained -p:PlatformTarget=x64 -o windows/artifacts/win-x64
.\windows\artifacts\win-x64\XboxRemoteLAN.exe
```

Vincula la cuenta en el navegador, elige la Xbox y, para fijar la ruta a una dirección, introduce la IPv4 privada que indica la consola. Para la primera prueba física, selecciona **1080p** y pulsa **Conectar**. Cuando haya vídeo, prueba **Máxima · 1440p** y comprueba las dimensiones recibidas. El test de velocidad mide diez segundos de tráfico de juego y depende de la escena.

## Pantalla completa, HUD y NVIDIA

El botón **Pantalla completa** y **F11** amplían el vídeo sin abrir otra sesión. Pulsa **Esc** para volver y **F8** para alternar el HUD. La entrada se mide con los fotogramas completos del RTP recibido. La salida cuenta los fotogramas enviados al compositor de WebView2 y el ping se obtiene del par ICE de la Xbox.

El HUD indica **Vídeo original** mientras la imagen sale directamente de WebView2. **F9** alterna NVIDIA FG 2×, 3×, 4× y desactivado. El cliente usa Video Frame Generation de Maxine para interpolar pares RGBA. Los FPS de entrada se miden en el RTP de Xbox y los de salida cuentan los fotogramas presentados por el cliente. El audio permanece en WebView2.

Con vídeo recibido a **1080p**, **F10** alterna **DLSS SR 1440p**. Se puede combinar con FG. DLSS procesa los originales de Xbox mediante NGX, con movimiento estimado por bloques y un plano de profundidad fijo. FG interpola después entre los originales reescalados. Para compilar el módulo, ejecuta `windows/Native/Build-DlssProbe.ps1 -SdkDirectory <ruta-al-SDK-DLSS>` desde una consola de desarrollo x64 de Visual Studio y vuelve a publicar la aplicación. El modelo NVIDIA se busca en `NvidiaDlss` junto al ejecutable, en el runtime de la instalación local de Veyra o en la ruta absoluta de `XBOX_REMOTE_LAN_DLSS_RUNTIME` si está definida.

**Imagen** o **F7** abre el panel de brillo, contraste, saturación, tono y nivel de rojo, verde y azul. Los ajustes se ven en directo, se aplican a la imagen presentada con o sin efectos y se guardan al cerrar el panel.

Para preparar el runtime local, usa `powershell -File windows/Install-NvidiaVfg.ps1`. El script reanuda la descarga oficial del wheel de NVIDIA, comprueba el SHA-256 y extrae las cinco bibliotecas de VFG y sus licencias. Requiere aproximadamente 436 MB de descarga. El cliente carga las bibliotecas desde `NvidiaVfx` junto al ejecutable o desde la ruta absoluta indicada por `XBOX_REMOTE_LAN_NVIDIA_VFX`. La distribución normal del cliente se genera sin las bibliotecas propietarias. [Paquete oficial de NVIDIA](https://pypi.nvidia.com/nvidia-vfx/) · [SDK Video Frame Generation](https://docs.nvidia.com/maxine/vfx/latest/Filters/VideoFrameGeneration.html)

La presentación experimental usa memoria compartida con WebView2 y copias RGBA. La RTX 5070 Ti generó fotogramas de prueba a 1280 × 720 en aproximadamente 2,5–2,7 ms por operación, incluidas las copias CUDA. En la partida real a 1440p el HUD confirmó que el efecto llegó a activarse, pero la primera versión del presentador no sostuvo 60 fps. Se desacopló la captura del intervalo de presentación y la prueba sintética pasó con el cambio. La cadencia de esta revisión sigue pendiente de medir con la Xbox.

Para probar la entrega de H.264 desde PowerShell, establece `$env:XBOX_REMOTE_LAN_ENCODED_VIDEO = '1'` antes de abrir Xbox Remote LAN. El receptor debe conectarse a `\\.\pipe\XboxRemoteLAN.Video` desde la misma cuenta de Windows. La app envía unidades H.264 durante la reproducción por LAN. Cada unidad empieza con cuatro enteros de 32 bits little-endian que indican longitud, secuencia, timestamp RTP y si la unidad es un fotograma clave, seguidos por los bytes H.264. Ante un salto de secuencia, el receptor debe esperar el siguiente fotograma clave. La cola conserva hasta cuatro unidades y la app sigue mostrando el vídeo original durante esta prueba.

NVIDIA también distribuye el núcleo Maxine VFX y los modelos por separado a través de NGC. [Instalación de NVIDIA Maxine VFX](https://docs.nvidia.com/maxine/vfx/latest/WindowsVFXSDK/InstalltheVFXSDK.html) · [Referencia de extracción de H.264 en WebView2](https://github.com/Likely7/Veyra-NRVideo/pull/289)

## Historial de validación

- PC x64 con Windows compilación 26300, .NET SDK 10.0.402 y WebView2 158.0.4370.61. La ventana se abrió, la cuenta se vinculó y la Xbox Series S apareció en la lista.
- Pasaron 23 comprobaciones del núcleo. Una prueba del módulo multimedia en Edge generó una oferta H.264/Opus de recepción, cuatro canales ordenados y candidatos UDP de host, sin techo de bitrate.
- Una segunda prueba en Edge conectó dos pares WebRTC locales sin servidores ICE. El módulo comprobó el par UDP, decodificó y mostró un vídeo sintético de 320 × 180 y recibió contadores de tráfico.
- Prueba física a 1080p con IPv4 manual. La consola respondió al ping en 1 ms y Xbox aceptó la solicitud. La sesión agotó la espera en `Provisioning` antes de negociar ICE.
- El siguiente intento con Máxima recibió HTTP 400 en la etapa de preparación.
- Otro intento a 1080p llegó a `Provisioned`, pero el primer keepalive devolvió `SessionInUnexpectedState`. El cliente se ajustó para continuar tras ese rechazo, como hace macOS. En el intento posterior Xbox devolvió `ProvisioningTimedOut` antes de negociar ICE.
- En la última repetición a 1080p, la IP manual fue alcanzable en la LAN, con un ping de 3 ms. Durante `Provisioning` el proceso mantenía una conexión TCP 443 con el servicio de Xbox. La espera terminó antes del intercambio de candidatos ICE.
- Tras reiniciar la Series S, Windows confirmó un par ICE UDP directo hacia la IPv4 privada manual. Los canales abrieron y Xbox confirmó el saludo. Se recibieron 151 paquetes RTP de vídeo con cero fotogramas completos y cero decodificados antes del tiempo de espera.
- La compilación posterior dejó que WebRTC negociara su lista completa de códecs y solicita otro fotograma clave mientras espera el vídeo. La prueba local de vídeo pasó. En la siguiente repetición con la Xbox, el aprovisionamiento volvió a agotar la espera antes de ICE.
- Después de confirmar una nueva sesión funcional a 1080p en macOS, Windows decodificó vídeo real de la misma Series S a 1920 × 1080 por el par UDP directo hacia su IPv4 privada. Durante la reproducción se observaron 1–2 ms de RTT y aproximadamente 14–18 Mb/s de bajada. macOS usa libwebrtc directamente y Windows lo usa mediante WebView2. Ambos envían el perfil de sesión `windows`, con dimensiones nominales de 1920 × 1080.
- El test en esa partida midió 18,05 Mb/s de bajada media, 0,05 Mb/s de subida media, un pico de bajada de 20,85 Mb/s y un ping medio de 2,9 ms. Al seleccionar Máxima en la misma sesión se recibieron 2560 × 1440 por LAN, con una muestra de 27,84 Mb/s de bajada y 4 ms de RTT.
- Al cambiar a 720p en esa sesión se recibieron 1280 × 720. Se dejó la sesión en Máxima.
- La compilación con HUD se comprobó en pantalla completa a 2560 × 1440 y al volver a la ventana original. Una prueba de vídeo sintético en Edge confirmó los contadores de entrada y salida y la extracción de unidades H.264, incluido un fotograma clave. Se comprobó por separado la entrega de unidades en la tubería local.
- En la sesión real a 1440p, el HUD midió 59,5 fps de entrada y 59,5 fps de salida, con 1 ms de RTT. Estos contadores no distinguen si el juego repite una imagen en dos fotogramas del stream.
- Windows detectó el mando Bluetooth. Un par WebRTC local recibió el registro de la ranura 0 y los informes binarios. En la Xbox física el mando respondió en el menú y dejó de responder dentro del juego. El rechazo de las transacciones táctiles tampoco corrigió el fallo en el juego. El cliente macOS es la referencia funcional.
- En la última prueba de reconexión previa a ese cambio, Xbox respondió `ProvisioningTimedOut · WaitingForServerToRegister`. El cliente ahora espera el cierre del motor multimedia y reintenta el borrado de sesión ante errores transitorios. Queda por comprobar si los reinicios de consola dejan de ser necesarios.
- Si se interrumpe el cierre, el cliente conserva un registro cifrado sin credenciales y reintenta eliminar esa sesión antes de abrir otra en la misma región. Las sesiones de otra instancia activa quedan protegidas por un bloqueo de archivo. Sigue pendiente reproducir en hardware una caída con cierre remoto fallido.
- Quedan pendientes la confirmación del audio y el mando Bluetooth. El comportamiento tras cortar Internet con la LAN activa también sigue pendiente.

## Licencias

El código se rige por la [licencia del proyecto](../LICENSE). Los protocolos se portaron desde la referencia Swift basada en Greenlight e iGreenLight. El paquete incorpora sus avisos, los términos y avisos del SDK WebView2, y los avisos de ProtectedData. [Avisos del repositorio](../Licenses/) · [Licencia MIT de .NET](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT)
