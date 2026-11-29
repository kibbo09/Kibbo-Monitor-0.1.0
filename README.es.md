# Kibbo Monitor

[English](README.md) · [Hoja de ruta](ROADMAP.md)

Aplicación de escritorio para Windows 10 x64 desde la versión 2004 (compilación 19041) y Windows 11 x64. Lee sensores reales de CPU, GPU, memoria, almacenamiento y red mediante LibreHardwareMonitor y Windows.

![Panel de Kibbo Monitor con lecturas reales de CPU, GPU y memoria](assets/screenshots/overview.png)

## Funciones

- **Historial** guarda mediciones seleccionadas en SQLite aproximadamente cada 15 segundos. Se pueden comparar períodos, exportar CSV o JSON y configurar la retención. El valor inicial es 30 días. La base está en `%LOCALAPPDATA%\KibboMonitor\history.db`.
- **Procesos** muestra CPU, RAM, tiempo activo, usuario, ruta y uso de GPU cuando está disponible. Permite buscar, filtrar, ordenar y finalizar procesos elegibles con confirmación.
- **Discos y red** muestran unidades físicas, volúmenes, actividad, datos SMART compatibles, direcciones IP y tráfico. En Red podés ingresar una IP o un nombre de host para medir la latencia ICMP.
- **Juegos** detecta juegos de Steam en primer plano y permite elegir otros procesos con una ventana. Guarda la duración y las estadísticas de hardware de las últimas 250 sesiones y permite exportarlas a CSV o JSON. El overlay se activa desde Juegos y se ajusta en Configuración.
- **Diagnósticos** consulta el registro Sistema de Windows para identificar eventos críticos, reinicios inesperados, pantallazos azules, WHEA y errores de controladores o discos. Lista los minidumps disponibles y sus metadatos, muestra indicios de sensores y SMART, y exporta informes TXT, JSON o HTML.
- **Alertas** conserva las reglas y el historial reciente en el equipo. Podés ajustar el umbral, la duración y la gravedad para temperaturas, carga de CPU/GPU/RAM y espacio libre de discos. Las notificaciones de Windows son opcionales y dependen de la configuración del sistema.

Los gráficos en vivo mantienen hasta tres minutos en memoria. El idioma, el tema, las unidades y el intervalo de monitoreo se pueden cambiar durante la sesión.

## Instalar en Windows

Los dos paquetes x64 incluyen el runtime de escritorio de .NET. Verificá qué ediciones de Windows admite Microsoft para .NET 10. [Requisitos de .NET en Windows](https://learn.microsoft.com/es-es/dotnet/core/install/windows#supported-versions)

- Ejecutá **KibboMonitor-Setup.exe** para instalarlo en tu cuenta y crear un acceso directo en Inicio. Podés desinstalarlo desde **Configuración → Aplicaciones**. El historial y las preferencias quedan en `%LOCALAPPDATA%\KibboMonitor`.
- Extraé **KibboMonitor-Portable.zip** en una carpeta donde puedas escribir y abrí **KibboMonitor.App.exe**. Conservá `KibboMonitor.portable` junto al ejecutable. La versión portable guarda el historial y las preferencias en la carpeta `Data` del mismo directorio.
- Podés comparar los hashes de ambos archivos con `SHA256SUMS.txt` mediante `Get-FileHash -Algorithm SHA256`. Las compilaciones locales se distribuyen sin firma digital.

Para capturar FPS y frametime, seleccioná el **ejecutable de consola x64** de PresentMon en Juegos y habilitá la captura antes de iniciar una sesión. Windows debe permitir la captura ETW para el proceso seleccionado. Los FPS miden la cadencia de presentación de la aplicación y los P95/P99 se expresan en milisegundos de frametime. Si no se obtienen cuadros, la aplicación muestra N/A. El overlay está pensado para juegos en ventana o en ventana sin bordes. [PresentMon v2.6.0](https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.0) · [Documentación de consola](https://github.com/GameTechDev/PresentMon/blob/v2.6.0/README-ConsoleApplication.md)

Para compilar y ejecutar desde el código fuente con el SDK de .NET 10:

```powershell
dotnet build KibboMonitor.sln
dotnet run --project src/KibboMonitor.App
```

Pruebas de integración en Windows:

```powershell
dotnet run --project tests/KibboMonitor.Infrastructure.Tests
dotnet run --project tests/KibboMonitor.Hardware.Tests
dotnet run --project tests/KibboMonitor.Diagnostics.Tests -- --live
```

La disponibilidad de lecturas depende del hardware, los controladores, los permisos y las políticas de Windows. La aplicación muestra N/A para las lecturas principales que faltan. El código de Kibbo tiene licencia MIT.

## Generar los paquetes

Con PowerShell 7, el SDK de .NET 10 e Inno Setup 6.3 o posterior, ejecutá desde la carpeta del repositorio. Pasá `-IsccPath` si el compilador está fuera de su ubicación estándar.

```powershell
./scripts/Build-Distribution.ps1
./scripts/Test-Distribution.ps1 -SetupPath ./artifacts/KibboMonitor-Setup.exe -PortablePath ./artifacts/KibboMonitor-Portable.zip
```
