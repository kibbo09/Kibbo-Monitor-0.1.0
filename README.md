# Kibbo Monitor

**Monitor de hardware, rendimiento en juegos y diagnósticos para Windows.** Kibbo Monitor reúne lecturas en vivo, historial y eventos del sistema para investigar caídas de rendimiento, temperaturas altas o reinicios inesperados. El panel principal usa una estética negra y roja con medidores compactos y gráficos por componente.

![Panel principal de Kibbo Monitor con lecturas de CPU, GPU y memoria](assets/screenshots/overview.png)

## Monitoreo en tiempo real

| Sección | Qué podés ver |
| --- | --- |
| **CPU** | Carga, frecuencia y temperatura según los sensores disponibles. |
| **GPU** | Uso, frecuencia, temperatura y memoria de video (VRAM). |
| **Memoria** | RAM usada, disponible y porcentaje de ocupación. |
| **Almacenamiento** | Discos físicos, espacio por volumen, velocidad de lectura y escritura, y datos SMART cuando el dispositivo los expone. |
| **Red** | Adaptadores, direcciones IP, velocidad de subida y bajada, tráfico acumulado y prueba de latencia bajo demanda. |
| **Procesos** | PID, uso de CPU, RAM y GPU, tiempo de ejecución, propietario y ruta del ejecutable cuando Windows los informa. Podés buscar, ordenar, filtrar por usuario y finalizar procesos admitidos con confirmación. |

## Historial

Kibbo Monitor registra métricas seleccionadas en SQLite aproximadamente cada 15 segundos. Podés consultar desde los últimos 15 minutos hasta 30 días, comparar con el período anterior y ver mínimos, promedios y máximos. La retención predeterminada es de 30 días y se puede configurar. El historial se puede exportar en CSV o JSON.

## Juegos y overlay

- **Sesiones de juego.** Detecta juegos en primer plano que reconoce en las bibliotecas locales de Steam. También podés iniciar una sesión manual para otra aplicación abierta. El historial guarda hasta 250 sesiones con duración, promedios y máximos de carga, temperatura y memoria del sistema. Se puede exportar en CSV o JSON.
- **FPS y frametime.** La integración opcional con PresentMon mide la frecuencia y el intervalo entre llamadas de presentación del proceso seleccionado. Muestra FPS, frametime en milisegundos y percentiles P95 y P99 cuando hay datos de captura. Windows debe permitir el acceso a las trazas ETW.
- **Overlay configurable.** Muestra las métricas que elijas sobre el escritorio o un juego en ventana o sin bordes. Podés elegir el monitor, la esquina, el tamaño y la opacidad.

## Diagnósticos y alertas

- **Eventos de Windows.** Consulta el registro del sistema para identificar reinicios inesperados, pantallazos azules, errores de hardware WHEA y problemas de controladores o almacenamiento.
- **Minidumps e informes.** Lista los minidumps disponibles con su nombre, fecha y tamaño. Los informes reúnen eventos, hallazgos de sensores y estado SMART disponible. Se pueden exportar en TXT, JSON o HTML.
- **Alertas configurables.** Definí umbrales, duración y severidad para temperaturas, uso de CPU, GPU y RAM, y espacio libre en disco. El registro de alertas se guarda localmente y las notificaciones de Windows son opcionales.

## Interfaz y datos

La interfaz está disponible en español e inglés, con tema oscuro negro y rojo, tema claro, temperaturas en °C o °F e intervalo de actualización configurable. El historial, los resúmenes de sesiones, las alertas y las preferencias del overlay se guardan en el equipo.

## Estado del proyecto

La versión **0.1.0** está desarrollada en C# con WPF y .NET 10 para Windows x64. La disponibilidad de las lecturas depende del hardware, los controladores y los permisos de Windows. La captura en vivo con PresentMon y el overlay en pantalla completa exclusiva siguen pendientes de validación. [Hoja de ruta](ROADMAP.md) · [Registro de cambios](CHANGELOG.md)

El código de Kibbo Monitor se distribuye bajo la [licencia MIT](LICENSE).
