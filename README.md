# Thrud

Lenguaje de scripting para videojuegos con tipado estático fuerte, escrito en C# 14 y .NET 10.

El diseño está en [docs/arquitectura.md](docs/arquitectura.md).

## Desarrollo

Abre `Thrud.slnx` en Visual Studio 2026. Hace falta el SDK de .NET 10, que `global.json` fija aunque haya otro más nuevo instalado.

```powershell
dotnet build Thrud.slnx
dotnet test --solution Thrud.slnx
dotnet run -c Release --project benchmarks/Thrud.Benchmarks -- --filter '*'
```

Para comprobar el núcleo con NativeAOT, abre «Developer PowerShell for VS»; necesita las herramientas de C++:

```powershell
dotnet publish tests/Thrud.AotSmoke -c Release -r win-x64
```
