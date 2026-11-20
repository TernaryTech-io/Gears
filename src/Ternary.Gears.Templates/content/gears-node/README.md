# GearsNodes

Node types for a Gears project's pipelines.

- Each node type is a class with `[NodeType]`, deriving from `Node<TSettings>` (one item at a
  time) or `SetNode<TSettings>` (several at once). `Nodes/GreetingNode.cs` is an example.
- Its settings class is what the node's inspector shows.
- Its constructor can take services. Register your own in a class that implements
  `IGearsNodeServices`.

## Send it to the server

```
gears nodes push
```

This packs the project and sends the package to the project named in `gears-node.json`. The
server keeps it in the project's `.gears/nodes`, so each environment runs the package at its
commit, and lists its node types. They show in the canvas's palette.

Raise `<Version>` in `GearsNodes.csproj` when you change the package. Pushing the same version
again replaces it.
