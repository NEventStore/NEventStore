This page is for contributors building the library, not applications that use its NuGet packages. From the repository root, restore and build the solution:

```sh
dotnet restore ./src/NEventStore.Core.sln
dotnet build ./src/NEventStore.Core.sln -c Release --no-restore
```

Use the SDKs and test targets defined by the [current CI workflow](https://github.com/NEventStore/NEventStore/blob/develop/.github/workflows/ci.yml). Running the .NET Framework test target requires Windows. For release packaging, see the repository's [build script](https://github.com/NEventStore/NEventStore/blob/develop/build.ps1) and [pack workflow](https://github.com/NEventStore/NEventStore/blob/develop/.github/workflows/pack-and-publish.yml). Legacy Windows performance counters are not required for a modern .NET build.
