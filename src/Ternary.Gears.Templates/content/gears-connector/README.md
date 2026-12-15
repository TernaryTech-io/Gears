# MyConnector

<!--#if (connector) -->
A Gears **connector**: everything a Gears project needs to work with one outside system. Gears
finds its parts by their attributes and interfaces, so nothing else needs registering.

| Folder | What it holds |
|---|---|
| `Connector.cs` | `[assembly: GearsConnector]`: its name, key (`my-connector`), icon and docs. |
<!--#if (service) -->
| `Authentication/` | The **credentials shape** (the fields the Studio's Vault asks for), how a request is signed in, and the Studio's **Test** button. |
| `Functions/` | `ServiceClient`: **every call** to the service. Everything else calls it, never the service. Its calls are an example API's: change them to the service's own. |
<!--#endif -->
<!--#if (useStorage) -->
| `Storage/` | A **storage kind**: it's listed on the Storages page, and each storage is a drive in the File Explorer. `ServiceStorageProvider` does the basic operations; add a capability flag for each thing the service does itself (folders, moves, a change feed). |
<!--#endif -->
<!--#if (useDatabase) -->
| `Database/` | A **database kind**: a Database Data Source whose connection the service resolves (an address and a login that expires). Gears queries it with its own provider (PostgreSQL here); the server resolves it again before it expires. |
<!--#endif -->
<!--#if (useOptions) -->
| `Options/` | A **pick list** for settings: the folders a credential can see. A setting uses it with `[Picks(SettingPicks.Option, Source = FolderOptions.Key)]`. |
<!--#endif -->
<!--#if (nodes) -->
| `Nodes/` | **Node types**, in the canvas's palette under the connector's name. |
<!--#endif -->
<!--#if (tests) -->
| `MyConnector.Tests/` | Its **tests**, against a fake service (`FakeHttpHandler`, `ConnectorTestKit`). |
<!--#endif -->
<!--#else -->
Node types for a Gears project's pipelines.

- Each node type is a class with `[NodeType]`, deriving from `Node<TSettings>` (one item at a
  time) or `SetNode<TSettings>` (several at once). `Nodes/GreetingNode.cs` is an example.
- Its settings class is what the node's inspector shows.
- Its constructor can take services. Register your own in a class that implements
  `IGearsNodeServices`.
<!--#endif -->

## Send it to the server

It lives in the project's `nodes/` folder, and the Worker (`src/{Project}.Worker`) references it.
Commit it, then:

```
gears push
```

<!--#if (connector) -->
The server builds the Worker with it and lists what it has: its node types in the canvas's
palette, its credential shapes in the Vault, and its storage kinds on the Storages page.
<!--#else -->
The server builds the Worker with it and lists its node types in the canvas's palette.
<!--#endif -->
Each environment runs it as it was at its commit. `gears pull` brings back the Worker's
reference to it, so `dotnet build` builds both here too.
<!--#if (tests) -->

## Test it

`gears build` runs its tests with the project's other checks, or run them here:

```
dotnet test MyConnector.Tests
```
<!--#endif -->

## Share it

`dotnet pack -c Release` makes a package. Push it to a NuGet feed, and add it to another project
from the Studio (Settings › Node packages), or keep the `.nupkg` in that project's `.gears/nodes`.
