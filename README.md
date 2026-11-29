<img src="assets/kibbo.svg" width="56" alt="Logo de Kibbo Monitor">

# Kibbo Monitor

![Versión 0.1.0](https://img.shields.io/badge/versión-0.1.0-B31D30)
![Windows x64](https://img.shields.io/badge/Windows-x64-292529)
![Licencia MIT](https://img.shields.io/badge/licencia-MIT-292529)

[English](README.en.md) · [Hoja de ruta](ROADMAP.md) · [Cambios](CHANGELOG.md) · [Contribuir](CONTRIBUTING.md)

Monitor de hardware para Windows con un panel negro y rojo, lecturas en vivo, historial local SQLite, administración de procesos, estadísticas de juegos, overlay, diagnósticos y alertas. Los sensores dependen del hardware, los controladores y los permisos de Windows.

![Panel de Kibbo Monitor con lecturas reales de CPU, GPU y memoria](assets/screenshots/overview.png)

## 1. Instalar o usar la versión portable

Los paquetes x64 incluyen .NET Desktop 10. La versión probada localmente fue Windows 10 22H2 x64. El mínimo técnico del instalador es la compilación 19041. Consultá las ediciones mantenidas en los [requisitos de .NET para Windows](https://learn.microsoft.com/es-es/dotnet/core/install/windows#supported-versions).

1. En **Releases**, descargá el instalador o el ZIP portable junto con `SHA256SUMS.txt`.
2. Para instalar, ejecutá **KibboMonitor-Setup.exe** y seguí el asistente. Para desinstalar, usá **Configuración → Aplicaciones**. El historial y las preferencias quedan en `%LOCALAPPDATA%\KibboMonitor`.
3. Para ejecutar la versión portable, extraé **KibboMonitor-Portable.zip** en una carpeta donde puedas escribir y abrí **KibboMonitor.App.exe**. Conservá el archivo `KibboMonitor.portable` junto al ejecutable. Los datos se guardan en `Data`, dentro de esa carpeta.

El instalador de v0.1.0 está sin firma digital. La versión portable final pasó la prueba de arranque y persistencia. La prueba con registro de desinstalación quedó pendiente porque el entorno denegó el acceso a HKCU. Una variante temporal completó la instalación y desinstalación y conservó el historial.

## 2. Compilar y ejecutar desde el código fuente

1. Instalá el [SDK de .NET 10](https://dotnet.microsoft.com/es-es/download/dotnet/10.0) y [PowerShell 7](https://learn.microsoft.com/es-es/powershell/scripting/install/installing-powershell-on-windows).
2. Extraé el ZIP de código fuente o cloná el repositorio. Abrí PowerShell en la carpeta que contiene `KibboMonitor.sln`.
3. Restaurá las dependencias, compilá y abrí la aplicación.

```powershell
dotnet restore KibboMonitor.sln
dotnet build KibboMonitor.sln -c Release --no-restore
dotnet run --project src/KibboMonitor.App -c Release --no-build
```

4. Cerrá la aplicación y ejecutá las pruebas desde la misma carpeta.

```powershell
dotnet run --project tests/KibboMonitor.Infrastructure.Tests -c Release --no-build
dotnet run --project tests/KibboMonitor.Hardware.Tests -c Release --no-build
dotnet run --project tests/KibboMonitor.Diagnostics.Tests -c Release --no-build -- --live
```

La captura opcional de FPS y frametime requiere el ejecutable de consola x64 de PresentMon. Seleccionalo en **Juegos** y habilitá la captura antes de iniciar la sesión. Windows debe permitir el acceso a ETW. [Descarga oficial de PresentMon](https://github.com/GameTechDev/PresentMon/releases/tag/v2.6.0)

## 3. Generar los paquetes y verificar los hashes

Si ya tenés el instalador, el ZIP portable y los hashes de v0.1.0, podés usar esos archivos en el paso de publicación. Si necesitás reconstruirlos, instalá [Inno Setup 6.3 o posterior](https://jrsoftware.org/inno-setup/downloads) y ejecutá estos comandos en PowerShell 7 desde la raíz.

```powershell
./scripts/Build-Distribution.ps1
Get-ChildItem ./artifacts
Get-FileHash -Algorithm SHA256 -LiteralPath ./artifacts/KibboMonitor-Setup.exe, ./artifacts/KibboMonitor-Portable.zip
Get-Content ./artifacts/SHA256SUMS.txt
```

El script crea los tres archivos en `artifacts`. Si el compilador de Inno Setup está en otra carpeta, pasá su ruta con `-IsccPath`. Compará los hashes de ambos binarios con los de su manifiesto. Si volvés a compilar, adjuntá el manifiesto generado en esa misma compilación.

Para probar el ciclo de instalación y desinstalación, usá un perfil de Windows con permiso para registrar aplicaciones por usuario y dejá Kibbo Monitor cerrado y desinstalado.

```powershell
./scripts/Test-Distribution.ps1 -SetupPath ./artifacts/KibboMonitor-Setup.exe -PortablePath ./artifacts/KibboMonitor-Portable.zip
```

## 4. Subir el código fuente a GitHub

1. Instalá [Git para Windows](https://git-scm.com/install/windows) e iniciá sesión en GitHub.
2. En GitHub, creá un repositorio vacío llamado **kibbo-monitor**. Elegí **Public** si querés que el código sea público. Dejá vacías las opciones para generar README, licencia y `.gitignore`, porque ya vienen en el proyecto.
3. Copiá la URL HTTPS que aparece en la pantalla del repositorio nuevo.
4. Abrí PowerShell en la carpeta extraída que contiene `README.md` y `KibboMonitor.sln`. Si Git te pide configurar la autoría, reemplazá estos valores por los tuyos. Podés usar el correo `noreply` de tu cuenta.

```powershell
git init -b main
git config user.name "TU_NOMBRE"
git config user.email "TU_CORREO_DE_GITHUB"
git add .
git status --short
git commit -m "Publicar Kibbo Monitor v0.1.0"
```

5. Reemplazá `TU_USUARIO` por tu cuenta de GitHub, o pegá la URL que copiaste. Si se abre el navegador para autenticarte, completá el inicio de sesión y volvé a PowerShell.

```powershell
git remote add origin https://github.com/TU_USUARIO/kibbo-monitor.git
git remote -v
git push -u origin main
```

6. Recargá la página en GitHub. Verificá que se vean el README, la captura y las carpetas `src`, `tests`, `installer` y `.github`. El workflow de Windows compila, prueba y genera artefactos cuando se ejecuta. Los binarios de distribución se adjuntan en **Releases**. [Guía de GitHub para subir código local](https://docs.github.com/en/migrations/importing-source-code/using-the-command-line-to-import-source-code/adding-locally-hosted-code-to-github?platform=windows)

### Alternativa desde el navegador

Si GitHub muestra el aviso «Try uploading fewer than 100 at a time», podés usar los dos lotes de código fuente. Extraé cada ZIP por separado. Desde la raíz del repositorio en GitHub, usá **Add file → Upload files**, arrastrá el contenido de `kibbo-monitor` del primer lote y confirmá el commit. Repetí con el segundo lote desde la misma raíz. Conservá los nombres y la estructura de las carpetas.

Al terminar, comprobá que GitHub muestre `README.md`, `.gitignore`, `src/` y `.github/workflows/build.yml`. Si el navegador omite archivos ocultos, usá los comandos Git del apartado anterior para subir el proyecto completo.

## 5. Publicar la release v0.1.0

1. En tu repositorio, entrá en **Releases** y abrí **Draft a new release**.
2. Escribí `v0.1.0` en el selector de etiquetas y elegí crearla. Seleccioná `main` como destino, en el commit que corresponde a los binarios.
3. Poné **Kibbo Monitor v0.1.0** como título. Usá [CHANGELOG.md](CHANGELOG.md) para redactar la descripción.
4. Adjuntá estos tres archivos de la misma compilación.

   - `KibboMonitor-Setup.exe`
   - `KibboMonitor-Portable.zip`
   - `SHA256SUMS.txt`

5. Guardá el borrador y comprobá que estén los tres adjuntos. Cuando esté listo, presioná **Publish release**.
6. Abrí la release publicada, descargá ambos binarios y comprobá sus SHA-256 con el manifiesto descargado. GitHub crea los archivos de código fuente asociados a la etiqueta. [Guía oficial de releases](https://docs.github.com/en/repositories/releasing-projects-on-github/managing-releases-in-a-repository)

## Estructura y licencias

- `src/` contiene la aplicación WPF, el núcleo, el acceso a hardware, los diagnósticos y la infraestructura de datos.
- `tests/` contiene las pruebas de hardware, infraestructura y diagnósticos.
- `installer/` y `scripts/` contienen el instalador Inno Setup, los scripts de distribución y los avisos de dependencias.
- `assets/`, `docs/` y `.github/` contienen los recursos visuales, la documentación y el workflow de compilación.

El código de Kibbo Monitor se distribuye bajo la [licencia MIT](LICENSE). Los paquetes incluyen los avisos de componentes de terceros. Consultá la [arquitectura](docs/architecture.md) y la [política de seguridad](SECURITY.md) para conocer más detalles.
