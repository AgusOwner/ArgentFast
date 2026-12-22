<p align="center">
  <img src="docs/logo.png" width="132" alt="Logo de ArgentFast">
</p>

<h1 align="center">ArgentFast</h1>

<p align="center">
  <b>Optimizador de Windows que explica lo que hace, guarda cómo estaba todo y lo deshace con un clic.</b>
</p>

<p align="center">
  <a href="https://discord.gg/gsMxTZYufp">Discord</a>
</p>

> [!WARNING]
> ArgentFast está en fase beta y modifica la configuración de Windows. Lee la vista previa antes de aplicar cambios.

## Requisitos

- Windows 10 u 11 de 64 bits
- Permisos de administrador

El ejecutable no está firmado, así que SmartScreen puede mostrar un aviso.

## Compilar

```
dotnet publish ArgentFast.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o out
```
