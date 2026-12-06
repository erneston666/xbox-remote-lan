# Entrega de Xbox Remote LAN para Windows

Estado al **6 de diciembre de 2026**. Se cerraron la app y la sesión de Xbox. Quedaron **cero sesiones pendientes** en el registro local.

## Pendientes prioritarios

1. **La imagen no se ve en Windows.** La Xbox y el cliente completaron ICE por UDP privado, DTLS, SCTP y el saludo. La oferta habitual negoció H.264, RTX y FEC. WebView2 contabilizó **151 paquetes de vídeo, todos RTX**, sin identificar el códec del flujo recibido y con **0 fotogramas completos, 0 decodificados y 0 clave**. Reenviar dimensiones, resolución y una petición de fotograma clave no recuperó el vídeo. Se confirmó el cierre y se negoció una segunda sesión con **H.264 sin RTX**. El saludo fue correcto y llegaron **0 paquetes de vídeo**. Sigue abierta la causa de la ausencia del flujo primario. El fallo ocurre antes de la presentación y de los efectos.
2. **El mando de Windows funciona en el menú de Xbox y deja de responder dentro del juego.** Windows detecta el mando Xbox por Bluetooth y la app llegó a registrar entrada dentro del juego. **En macOS funciona.** Se ajustaron el reloj del canal y el registro de la ranura 0. Se probó el formato de Swift y después la máscara de entrada física por control, cero puntos táctiles y el rechazo de transacciones táctiles. El envío binario y el registro pasaron en WebRTC local. El juego real siguió sin responder.
3. **DLSS 5 Neural Rendering en directo.** El [prototipo D3D12](../windows/Native/DlssNrProbe.cpp) creó y evaluó el efecto NGX a 1080p en la RTX 5070 Ti con el modelo local de Veyra 2.2.1. La lectura de salida devolvió valores de rojo FP16 0x3468 y 0x3b03, frente a las entradas 0x3000 y 0x3a00. Falta conectarlo al vídeo de Xbox, suministrar movimiento temporal y medir calidad, FPS y latencia. Sigue pendiente verificar qué runtime se puede distribuir. DLSS 5 aún no es una opción de la interfaz.

## Qué se implementó y verificó

| Área | Implementación y resultado |
| --- | --- |
| Cliente Windows | .NET 10, WPF y WebView2. Cuenta Microsoft, lista de consolas, IPv4 manual, juego remoto, test de velocidad y selección de 720p, 1080p y 1440p. Se recibió vídeo real en las tres resoluciones en pruebas anteriores. En 1440p se verificaron la ruta UDP privada y unos 60 fps. |
| Cierre y aprovisionamiento | Espera acotada y reintento tras timeout cuando Xbox acepta el cierre anterior. El registro de recuperación se cifra con DPAPI y se consulta al arrancar y antes de abrir otra sesión. Se comprobó el cierre de la ventana durante Provisioning con una sesión real y el registro volvió a cero. El aprovisionamiento sigue siendo intermitente y se observaron WaitingForServerToRegister y WNSError. |
| WebView2 | Detecta la caída del navegador o del renderizador. Conectar reconstruye el control. Se reprodujo la caída en el proceso de prueba de la app y se verificó que un intento posterior volvió a mostrar vídeo real. |
| Diagnóstico de vídeo | SDP resumido, códec recibido, RTP, RTX, pérdidas, fotogramas completos, decodificados y clave, PLI y NACK. La app vuelve a solicitar el vídeo al estancarse el arranque y reintenta con H.264 sin RTX si todos los paquetes iniciales son retransmisiones. En Edge local la oferta sin RTX decodificó vídeo. |
| Presentación y HUD | Pantalla completa con **F11** y HUD con **F8**. Muestra FPS de entrada y salida, ping, modelo, uso total y temperatura de GPU mediante NVML. Se identificó la RTX 5070 Ti en una sesión real. |
| Ajustes de imagen | **Imagen** o **F7** abre brillo, contraste, saturación, tono y niveles de rojo, verde y azul. Vista previa, restablecimiento, persistencia y filtros en Edge verificados. Los ajustes se aplican al vídeo original y a la salida de efectos. La comprobación visual con gameplay quedó pendiente. |
| NVIDIA FG | Maxine en 2×, 3× y 4× con **F9**. Los tres modos generaron intermedios en la 5070 Ti y se activaron en una sesión real. A 1440p, 4× llegó a presentar menos FPS que el vídeo original. |
| DLSS Super Resolution | Con entrada 1080p, **F10** activa la salida a 1440p mediante NGX D3D11. Usa movimiento estimado por bloques y profundidad fija. FG interpola después del reescalado. Se verificaron SR y SR + FG 2× en una sesión real. En una muestra, la salida de la combinación quedó por debajo de la entrada. |

En la prueba sintética con la RTX 5070 Ti, DLSS SR 1080p → 1440p tomó unos **4 ms por fotograma**. Con FG, el procesamiento tomó unos **10 ms por par a 2×, 12 ms a 3× y 15 ms a 4×**. Estas cifras todavía requieren mediciones de presentación y latencia en gameplay.

## Cómo retomar

- Sigue [windows/README.md](../windows/README.md) para compilar y publicar. El proyecto de pruebas pasó **23 comprobaciones**. Las pruebas locales de Edge cubrieron RTP y decodificación, la oferta H.264 sin RTX, registro y paquetes del mando, presentación de efectos y ajustes de imagen.
- [Build-DlssProbe.ps1](../windows/Native/Build-DlssProbe.ps1) genera las sondas y el módulo de SR con C++ x64, Windows SDK y el [SDK público DLSS de NVIDIA](https://github.com/NVIDIA/DLSS/tree/9981c6350dc58c0ce21f024fd65e31e851c31689). También se compiló en este PC con LLVM/MinGW en modo ABI MSVC y bibliotecas oficiales de Windows. Los SDK, modelos NVIDIA y compilaciones son artefactos locales excluidos de Git.
- Empieza con la Xbox a **1080p** y los efectos desactivados. Registra el códec negociado y los contadores de RTP, RTX y fotogramas después del saludo. Contrasta con una sesión de macOS en la misma consola y red. El commit [d79db79](https://github.com/erneston666/xbox-remote-lan/commit/d79db79) añadió [detección de vídeo detenido en Swift](../Sources/RemotePlay/VideoRecovery.swift) y peticiones acotadas de fotogramas clave.
- Cuando vuelva el vídeo, prueba el mismo mando y juego en las dos plataformas. Comprueba si la guía Xbox abre dentro del juego y observa el estado del canal de entrada al cambiar de título. Luego compara **1080p + DLSS SR** con **1440p directo**, primero con FG apagado y después con cada multiplicador.
- También quedan pendientes la confirmación del audio, la reconexión Bluetooth y la continuidad de una partida al cortar Internet manteniendo la LAN.
