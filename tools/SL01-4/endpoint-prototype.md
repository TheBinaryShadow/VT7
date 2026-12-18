# Reproducing the ordered SSH endpoint prototype

I use this diagnostic build to check which socket reaches SSH key exchange.
It adds an optional address list to SSH.NET 2026.0.1. The published package
and VT7's normal dependency lock have separate qualification records.

## Inputs on the development machine

- The locked stable project and its restored package cache under
  `artifacts/vt7/sshnet-stable/`. Build the Release x64 configuration of
  [VT7.Host.Stable.csproj](../SshNetStable/VT7.Host.Stable.csproj) to populate
  the twelve runtime assemblies. The same cache supplies the net462
  `System.ValueTuple` compile reference.
- Git, the .NET Framework 4.6.2 targeting pack, .NET SDK 11.0.100 and
  PolySharp 1.16.0's source generator from its NuGet package. These are local
  build tools. Windows 7 test machines do not need them.
- Save the [official source archive](https://codeload.github.com/sshnet/SSH.NET/zip/eaa52dba9555ca1ce57972557277c46733987dc5)
  as `artifacts/vt7/deps/sshnet-2026.0.1-source.zip`. Its SHA256 is
  `29E99B3BCAA35D076561A87EC7B0436D6DC0A35486C5D09C578E4EC813F129BE`.

## Build and verification

Run this command from the VT7 repository root after staging the inputs.

```powershell
.\tools\SL01-4\Build-EndpointPrototype.ps1
```

The script works offline. It verifies the source archive, compiler, generator,
tuple reference and official stable DLL, extracts a fresh source tree and
applies the [connector patch](sshnet-2026.0.1-ordered-endpoints.patch).
It emits PolySharp's generated files first, then compiles them in ordinal path
order. Compiling directly from the generator produced different metadata order
across clean runs. The script prints the final DLL hash and places it with its
runtime dependencies under `artifacts/vt7/sl014-upstream-prototype/bin/<SHA256>/`.
The adjacent `licenses` directory preserves the upstream MIT license and
third-party notices from the exact source archive, along with the locked
NuGet packages' license metadata and notices.

Two independent local builds yielded
`7AEE089850483A66D002EAEC00DB88C44B52511B0790F5C3AD0E6EA2D5048B3F`.
The assembly is unsigned and has version `2026.0.1.4` and informational version
`2026.0.1-vt7-sl014-local`. Use a fresh process for each tested assembly.

## What changed inside the connector

`ConnectionInfo.HostAddresses` accepts a copy of the ordered addresses for
direct connections. The default null value keeps the upstream hostname path.
Empty arrays, null elements and configuring addresses on a proxy are rejected.
Both accessors copy array entries, including mutable IPv6 scope IDs.

The direct connector hands the whole list to one socket. On .NET Framework it
uses the platform's `BeginConnect(IPAddress[], port, ...)` and joins
`EndConnect`. The library hands this same socket to the SSH handshake. A
successful TCP dial completes address selection before any banner or host-key
exchange. There is one automatic connection budget across addresses. Cancellation
closes the in-flight socket and joins completion before disposing the token
registration. [Framework socket implementation](https://github.com/microsoft/referencesource/blob/ec9fa9ae770d522a5b5f0607898044b7478574a3/System/net/System/Net/Sockets/Socket.cs#L2840-L2875)

`ConnectionInfo.CurrentServerAddress` reports a copy of the selected numeric
peer at TCP handoff. A subsequent SSH or trust failure preserves that selection
for review. The next direct dial clears it. The requested hostname stays in
`ConnectionInfo.Host` throughout. As upstream documents, each in-flight
session needs its own `ConnectionInfo`.
