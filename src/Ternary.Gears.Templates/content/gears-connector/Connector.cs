using Ternary.Gears.Connectors;

// This project is a connector: Gears lists its node types under its name, and finds its
// credential shapes (Authentication/), its storage kinds (Storage/), its database kinds (Database/) and its options (Options/)
// here. Key is what storages, pickers and node types refer to it by.
[assembly: GearsConnector("MyConnector", Key = "my-connector", Description = "What the connector connects to.", Icon = "plug")]
