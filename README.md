# Thrud

A statically and strongly typed, general-purpose scripting language that any .NET program can embed, written in C# 14 and .NET 10.

The design is in [docs](docs/README.md).

## Development

Open `Thrud.slnx` in Visual Studio 2026. You need the .NET 10 SDK, which `global.json` selects even if a newer one is installed.

```powershell
dotnet build Thrud.slnx
dotnet test --solution Thrud.slnx
dotnet run -c Release --project benchmarks/Thrud.Benchmarks -- --filter '*'
dotnet run -c Release --project benchmarks/Thrud.Benchmarks -- --quick   # VM against C# and Lua, in a minute
```

To check the core with NativeAOT, open "Developer PowerShell for VS"; it needs the C++ tools:

```powershell
dotnet publish tests/Thrud.AotSmoke -c Release -r win-x64
```
