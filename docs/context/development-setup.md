# Development Setup

## Current Machine State

Verified on 2026-06-14:

- .NET SDK: `10.0.301`
- .NET runtime: `10.0.9`
- Android workload: installed
- MAUI Windows workload: installed
- Android Debug Bridge: installed at `C:\Program Files (x86)\Android\android-sdk\platform-tools\adb.exe`
- Connected Android devices: none at the time of verification

`dotnet` was not visible through `PATH` in the current Cursor terminal, but it worked through:

```powershell
C:\Progra~1\dotnet\dotnet.exe
```

## Recommended PATH Entries

Add these to the user or system `PATH`:

```text
C:\Program Files\dotnet
C:\Program Files (x86)\Android\android-sdk\platform-tools
```

Open a new terminal after changing `PATH`.

## Verification Commands

```powershell
dotnet --info
dotnet workload list
adb version
adb devices
dotnet restore .\PrsMon.sln
dotnet build .\PrsMon.sln -c Debug
dotnet test .\PrsMon.sln -c Debug --no-build
```

## Known Good State

The solution was verified after moving to `.NET 10`:

```text
dotnet restore PrsMon.sln   OK
dotnet build PrsMon.sln     OK, 0 warnings, 0 errors
dotnet test PrsMon.sln      OK, 2 passed
```

## Android Device Setup

To deploy the mobile companion to a phone:

1. Enable Developer Options.
2. Enable USB debugging.
3. Connect over USB.
4. Accept the debug authorization prompt on the phone.
5. Confirm with `adb devices`.

Wireless debugging can come later.
