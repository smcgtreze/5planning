# Planning application foundation

The initial desktop shell is a .NET 10 WPF application in
[`Planning.Client`](./Planning.Client/Planning.Client.csproj). Its gRPC endpoint
is configured in [`appsettings.json`](./Planning.Client/appsettings.json);
the default points to the local C++ server at `http://127.0.0.1:50052`.

The application contract is
[`planning.proto`](./proto/planning.proto). It defines the editor and planning
RPC shapes and is the shared source for application enum types. The C++ server
implements the server-info handshake, entity CRUD RPCs, weekly assignment CRUD,
and daily fleet-plan reads.

The Stops, Drivers, and Vehicles tabs support list, search, create, edit, and
delete through gRPC. Drivers also support dated unavailability events. The
Traffic plan tab provides Monday-based week navigation and assignment
create/change/delete operations. Assignment validation on the server rejects
unavailable drivers, missing entities, and duplicate driver/vehicle assignments
on a date. Search is applied client-side to the records currently loaded. The
server stores records in memory, so they are lost when it stops.
The shared enum values are placeholders until canonical option lists are
provided.

The Daily fleet tab requests a selected day's assignments from the server and
shows a 24-hour axis with server-owned schedule blocks. Assignments use local
`YYYY-MM-DDTHH:mm` start/end times and an explicit IANA-style time-zone label.
Schedules may cross midnight. The contract also carries scheduled stops,
entry/exit kinds, interruptions with reasons, and passenger-load intervals.
The server validates chronology, overlap, resource use, and stop/load/interrupt
membership; it returns passenger capacity conflicts in the daily plan. The WPF
timeline renders time-scaled blocks, stop labels, interruption bands, and
capacity-conflict borders.

## Run the WPF client

On Windows with the .NET 10 SDK:

```powershell
dotnet run --project .\Planning.Client\Planning.Client.csproj
```

The client displays connection status. **Refresh all** retries the connection
handshake and reloads the records. To connect to another development endpoint,
change `ServerAddress` in `Planning.Client\appsettings.json`.

## Build the local C++ server

Install Visual Studio C++ Build Tools, CMake, and vcpkg with gRPC
(`vcpkg install grpc:x64-windows`). Then build and run from the workspace root:

```powershell
$env:VCPKG_ROOT = "$env:USERPROFILE\vcpkg"
cmake -S .\Planning.Server `
  -B .\Planning.Server\build `
  -DCMAKE_TOOLCHAIN_FILE="$env:VCPKG_ROOT\scripts\buildsystems\vcpkg.cmake" `
  -DVCPKG_TARGET_TRIPLET=x64-windows
cmake --build .\Planning.Server\build --config Release
.\Planning.Server\build\Release\planning_cpp_server.exe 50052
```

The C++ server binds to loopback and uses insecure gRPC credentials for local
development only. Do not expose this endpoint to an untrusted network.
