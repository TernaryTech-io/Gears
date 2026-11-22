# GearsNodes

Node types for a Gears project's pipelines.

- Each node type is a class with `[NodeType]`, deriving from `Node<TSettings>` (one item at a
  time) or `SetNode<TSettings>` (several at once). `Nodes/GreetingNode.cs` is an example.
- Its settings class is what the node's inspector shows.
- Its constructor can take services. Register your own in a class that implements
  `IGearsNodeServices`.

## Send it to the server

It lives in the project's `nodes/` folder, and the Worker (`src/{Project}.Worker`) references it.
Commit it, then:

```
gears push
```

The server builds the Worker with it and lists its node types, which show in the canvas's
palette. Each environment runs it as it was at its commit. `gears pull` brings back the Worker's
reference to it, so `dotnet build` builds both here too.