# Ternary.Gears roadmap: bringing the pieces together

## Context

Ternary.Gears is meant to be a low-code **or** code-first framework for data-driven apps, built on
Ternary.Data. The pieces exist but don't fit together yet:

- **Ternary.Data**: mature and tested. It has 8 providers, `Db*` attribute auto-configuration and
  builders, and `Ternary.Data.Api` (the dynamic REST controller).
- **Ternary.Gears.Core** (`TernaryGears/src/Ternary.Gears.Core`): a partial port of
  FirstCitizens.Migrator.Core. It has work entities (`WorkBatch`, `WorkItem`, `WorkStep`,
  `ExecutionLog`, `ReviewItem`), `WorkerBase` (`BackgroundService`), `WorkRunner`, `GearsService`
  and `GearsAppBuilder`.
  - **Problems:**
    - It references all 8 providers, plus two *test* projects (`Ternary.Data.Csv.Test`,
      `Ternary.Cmd.Console`).
    - It defines one Gears data source per provider in `Data/GearsDataSource.cs`.
    - It builds EF options itself (`BuildMsSqlOptions`, …), duplicating Ternary.Data's
      `UseXDataSource`.
    - It keeps its own registry (`ApplicationContext.RegisteredTypes`) when Ternary.Data now
      registers `DataSourceConfiguration` singletons.
    - `WorkerBase`'s constructor never assigns `_gearsService` or `_serviceBase`, so `Gears` and
      `Service` are null.
- **Ternary.Gears.Worker**: no `Program.cs` and not in `Ternary.Gears.slnx`. Its `Configuration/`
  and `Logging/` folders are stale copies of Core's.
- **Ternary.Gears.WebApi**: the default ASP.NET template. The old dynamic controller has moved to
  `Ternary.Data.Api`.
- **Ternary.Gears.Cli**: `Console.WriteLine("Hello, World!")`.
- **Ternary.Code** (`TernaryGears/Utilities/Ternary.Code/src`): a proof of concept.
  - **What's there:** a generic Roslyn code model (`CodeAssembly`, `CodeClass`, `CodeProperty`,
    `CodeAttribute`, `CodeArgument`, `CodeMethod`, all `RecordBase`). `CodeAssemblyBuilder`
    (`src/AssemblyBuilder.cs`) emits C# with `SyntaxFactory` and compiles it. The project has its
    own attributes (`src/Attributes/PropertyAttributes.cs`) and `GearsPropertyOptions`.
  - **Problems:**
    - There's no `.csproj`; one survives only in `Ternary/backup/Ternary.Code/src`, and it
      references Ternary.Gears.
    - There's no code→spec direction.
    - The spec (`Ternary/json-spec.json`) is the serialized code model, with
      `Id`/`CreatedBy`/`LastUpdate` on every node.
    - `tests/Ternary.CodeGen.Test` references a `Ternary.CodeAnalyzer` that no longer exists.
- **FirstCitizens.Migrator**: reference only (per its `AGENT.MD`). It shows the intended worker
  shape:
  - `WorkerBase<TService>` hosted services with `OnBeforeExecute` intake.
  - `WorkRunner<TService>` steps activated by name.
  - `WorkSteps` chains in appsettings (`Process`, `Worker`, `OnSuccessSteps`, `OnFailureSteps`,
    `Break*`, `Delay`), `GlobalProperties`, `ServiceOptions`.
  - A Cocona CLI that ships `dotnet new` templates from `content/` (Project, DbContext, Entity,
    Runner, Service, Worker) and project-only command groups (database, contexts, migrations).

**Outcome:**
- Ternary.Data stays the foundation.
- Gears.Core is provider-agnostic and holds the Gears domain and engine.
- Worker, WebApi and Cli are thin hosts over Core.
- Ternary.Code converts **JSON spec ⇄ C# `IRecord` models**, models only.

Decisions (confirmed):
- Core is provider-agnostic.
- Code→spec uses **both** reflection (source of truth) and Roslyn source analysis.
- Workflows are defined in code and config now, with models designed so they can move to the
  database later.
- The plan is saved in the repo as `TernaryGears/docs/ROADMAP.md`.

## Target architecture

```
Ternary.Data.Core / .Conversion / .Api / providers          (foundation, unchanged role)
        ▲
Ternary.Code            → Ternary.Data.Core only (+ Roslyn, MetadataLoadContext)
Ternary.Gears.Core      → Ternary.Data.Core, Ternary.Cmd(.Core), Ternary.Logging.Core
Ternary.Gears.Data.<P>  → Gears.Core + Ternary.Data.<P>   (one thin data source class each)
Ternary.Gears.Worker    → Gears.Core (+ chosen Gears.Data.<P>)      engine host
Ternary.Gears.WebApi    → Gears.Core + Ternary.Data.Api (+ chosen Gears.Data.<P>)
Ternary.Gears.Cli       → Gears.Core + Ternary.Code (+ templates package)   dotnet tool "gears"
Ternary.Gears.Templates → dotnet new templates (content/), packed with the Cli
```

## Phase 0: Housekeeping (first execution step)

1. Write this plan to `TernaryGears/docs/ROADMAP.md`.
2. Fix `Ternary.Gears.slnx`:
   - Add `Ternary.Gears.Worker`, `Ternary.Code`, `Ternary.Data.Api` and the new
     `Ternary.Gears.Data.*` projects.
   - Drop the `../Ternary.Data/tests/Ternary.Data.Csv.Test` entry.
3. `Ternary.Gears.Core.csproj`: remove the `ProjectReference`s to the test projects and to the
   providers (the providers move in Phase 3).
4. Delete Worker's duplicated `Configuration/` and `Logging/` (the Core copies are canonical).
   Diff them first and keep any newer logic.
5. Restore `TernaryGears/Utilities/Ternary.Code/Ternary.Code.csproj` from the backup, retargeted
   per Phase 2.

## Phase 1: Ternary.Data attribute gaps (prerequisite for Ternary.Code)

Map each old Ternary.Code concept onto Ternary.Data. Prefer standard DataAnnotations where EF
already honours them, and add `Db*` attributes only where nothing exists.

| Old Ternary.Code concept | Ternary.Data today | Action |
|---|---|---|
| `PropertyAttribute.Index/Unique` | `DbIndexAttribute` | none |
| `RelationPropertyAttribute` | `DbHasOne/HasMany/OwnsOne/OwnsMany` | none |
| `ArrayPropertyAttribute` | `DbHasMany(StoreAsCollection)` | none |
| Culture, currency symbols, date formats | `ConversionProviderAttribute` (`FormatProvider`, `DateFormatStrings`, `NumberStyles`) | none; the spec carries them |
| `DatePropertyAttribute.DateOnly/TimeOnly` | `DateOnly`/`TimeOnly` CLR types | none |
| `CodeProperty.Required` | n/a | honour `[Required]` in the base `BuildProperty` (`IsRequired`) |
| `StringPropertyAttribute.MaxLength`, `BinaryPropertyAttribute.MaximumBytes` | n/a | honour `[MaxLength]` / `[StringLength]` (`HasMaxLength`); also feeds LiteDb/Spreadsheet validation |
| `Decimal/CurrencyPropertyAttribute.Percision/Scale` | `DbColumn.TypeName` only | add `DbColumn.Precision`/`Scale` → `HasPrecision`; the spreadsheet derives its number format from scale |
| `CodeProperty.DefaultValue` | n/a | add `DbDefaultValueAttribute(object)` → `HasDefaultValue` |
| `PropertyAttribute.DisplayName` | n/a | honour `[Display(Name, Description)]` (already used by Settings); no DB effect, carried in the spec |
| `Min/Max*Value`, `RegExValidation` | n/a | honour `[Range]` / `[RegularExpression]` as spec and validation metadata only (no DB effect) |
| `DataTypeOption(DataTypeFormat)` UI type (Currency, Percent, …) | `Ternary.Data.Conversion.DataTypeFormat` enum exists | add `DbFormatAttribute(DataTypeFormat)` as a UI/display hint; the spreadsheet uses it for number formats |
| `StringPropertyAttribute.CasingFormat` | `CasingOption` exists | note only; revisit with the UI |

**Files:**
- `Ternary.Data.Core/Attributes/DbAnnotation/` (new attributes, `DbColumn` properties).
- `DataSource/Database/EFCoreDataSource-ModelBuilding.cs` (`BuildProperty`).
- LiteDb `BuildEntity`, Spreadsheet `ColumnMap`.

**Tests:** add the new attributes to the shared `TestModels.cs` and extend
`RelationshipTestsBase`/`BuilderTestsBase`.

## Phase 2: Ternary.Code redesign (models only, JSON ⇄ C#)

**Project:** `TernaryGears/Utilities/Ternary.Code`
- Target frameworks `net9.0;net10.0`.
- Reference only `Ternary.Data.Core` (which brings Conversion), `Microsoft.CodeAnalysis.CSharp`
  (plus `.Workspaces` for source analysis), and `System.Reflection.MetadataLoadContext`.
- Remove every `Ternary.Gears.*` using (`AssemblyBuilder.cs`, `GearsPropertyOptions.cs`).
- Delete `Attributes/PropertyAttributes.cs`, `GearsProperty*` and `DataTypeOptionAttribute` once
  Phase 1 has absorbed them.

**Spec model** (`Spec/`): plain POCOs (no `RecordBase`), System.Text.Json, with a `SpecVersion`.
- `ModelSpec`: `SpecVersion`, `Namespace`, `RecordInterface` (e.g. `ITestRecord`), `Records[]`,
  `Enums[]`, `OwnedTypes[]`.
- `RecordSpec`: `Name`, `BaseType` (`RecordBase` / `GuidRecordBase` / …), `Table`, `Schema`,
  `Properties[]`, `Relations[]`, `Indexes[]`.
- `PropertySpec`: `Name`, `Type` (CLR type keyword or name, plus `Nullable` and `Collection`),
  `Column` (`Name`, `Order`, `TypeName`, `Precision`, `Scale`), `Required`, `MaxLength`, `Default`,
  `Ignore`, `Format`, `Display`, `Validation` (`Range`, `Regex`), and `Conversion` (`ConvertTo`,
  `Converter`, `Provider`, plus format options).
- `RelationSpec`: `Property`, `Kind` (HasOne / HasMany / OwnsOne / OwnsMany), `Target`,
  `InverseRelation`, `InverseProperty`, `StoreAsCollection`.
- `IndexSpec`: `Name`, `Properties[]` (ordered), `Unique`, `Descending`, `Filter`. Ungrouped
  `DbIndex` becomes a single-property `IndexSpec`, and `GroupId` is reconstructed on generation.
- `EnumSpec` / `OwnedTypeSpec`: name plus members or properties.
- A JSON Schema file (`ternary-model.schema.json`), generated from the POCOs, for the future UI.

**Spec → code** (`Generation/ModelCodeGenerator`):
- Reuse the Roslyn emission helpers in `Extensions/AttributeSyntaxExtensions.cs` and
  `CodeMethodSyntax.cs`, and the `CodeAssemblyBuilder` compile step for validation.
- Emit one file per record (`partial class X : RecordBase, IRecordInterface`) with the `Db*`,
  DataAnnotations and `ConversionProvider` attributes. Also emit the record interface, enums and
  owned types.
- `Generate(ModelSpec) → IReadOnlyList<GeneratedFile>` (path + text). Writing to disk is the
  caller's job, which keeps it testable.

**Code → spec, two readers sharing one `ISpecReader` contract:**
- `Reading/AssemblyModelReader` (source of truth): loads a built assembly in a
  `MetadataLoadContext`, so nothing executes. It finds the record interfaces deriving from
  `IRecord` and their concrete types (mirroring `GetRecordTypesForInterface` in
  `Ternary.Data.Core/Extensions/ReflectionExtensions.cs`), and reads the attributes through
  `CustomAttributeData`. It applies the same mapped-property rules as the EF model builder: skip
  `[DbIgnore]`/`NotMapped`, and treat the `Db*Relation` attributes as relations.
- `Reading/SourceModelReader`: Roslyn `CSharpCompilation` over the project's `.cs` files plus
  `Ternary.Data.Core` metadata, using the semantic model to resolve attribute types and arguments.
  It works when the project doesn't build, and it preserves declaration order.
- A shared `SpecNormalizer` puts both readers' output in a canonical order, so round-trip
  comparisons are stable.

**Tests** (rewrite `tests/Ternary.CodeGen.Test` as xunit.v3 `Ternary.Code.Tests`):
- **Fixture:** `Ternary.Data/tests/Ternary.Data.Tests.Shared/Models/TestModels.cs`, which covers
  every attribute.
- **Round trips:**
  - Reflection reader → spec → generator → compile (`CodeAssemblyBuilder.Build`) → reflection
    reader → spec, which must equal the first spec.
  - The source reader over the generated files must equal the reflection reader's spec.
  - JSON serialize → deserialize must equal the original spec.
- **Golden file:** a JSON snapshot of the TestModels spec.

## Phase 3: Gears.Core, provider-agnostic

- `Ternary.Gears.Core` references `Ternary.Data.Core` (not the providers), `Ternary.Cmd(.Core)` and
  `Ternary.Logging.Core`. It keeps the Gears records (`IGearsDbRecord`: `WorkBatch`, `WorkItem`,
  `WorkStep`, `ExecutionLog`, `ReviewItem`, `SourceRecord`/`ISourceMap`) and `IGearsDataSource`.
- Move the five classes in `Data/GearsDataSource.cs` into `src/Ternary.Gears.Data.{SqlLite,MsSql,PgSql,MongoDb,LiteDb}`.
  Each project is one class plus a `UseGears<P>Database()` extension that wraps Ternary.Data's
  `Use<P>DataSource<IGearsDbRecord>`.
- `GearsWorkerBuilderExtensions.cs`:
  - Replace the provider `if/else`, `AssemblyLoader` and `Build*Options` with the provider package's
    extension.
  - Read settings with `DependenctInjectionExtentions.ReadSettings` / `TernaryDataSettings`
    (section `TernaryData`) instead of `GearsConfiguration.DatabaseSettings` /
    `ExternalConnections`.
  - Delete `ApplicationContext.RegisteredTypes`. Build `IDataSourceProviderResolver` the way
    `AddTernaryDataApi` does (from the `DataSourceConfiguration` singletons), and register it as the
    interface, not the concrete type.
- `Services/IServiceBase.cs`: make `IDataServiceBase` a thin extension of
  `IDataSourceProvider<TRecord, Key>`, adding `Context` and `Configuration`. `GearsService` derives
  from the provider base instead of re-implementing CRUD.
- Fix `WorkerBase` (assign `_gearsService` / `_serviceBase`) and the reversed
  `WithOnSuccessStep`/`WithOnFailureStep`. The bug exists in Migrator too.
- Keep `GearsAssemblyAttribute` / `IGearsBase.GetGearsTypes` for discovering runners and workers.

## Phase 4: Ternary.Gears.Worker, the work engine

Carry over the generic concepts from Migrator.Core. Leave OnBase, BMO, Splunk and the
Windows-service installer behind (the installer can return later as an optional package).

- **Library code** (in Core, `Domain/`):
  - `WorkerBase<TService>`: a `BackgroundService` with an interval loop and `OnBeforeExecute`
    intake hook.
  - `WorkRunner<TService>`: one step's logic, returning a `WorkResult`.
  - `WorkStep` chains, configured from `"WorkSteps"` in appsettings or a fluent `AddWorkflow(...)`
    API.
  - `WorkBatch`/`WorkItem` queue records in the Gears database, plus `ExecutionLog`, `ReviewItem`
    and `MigrationStatus`/`ProcessStatus`.
  - `PropertyCollection` for `GlobalProperties`.
- **Refinements:**
  - A concurrency-safe batch *claim* in `GearsService.QueryForWork`: a status transition plus
    `CorrelationId` and lease time, so several worker processes can share one queue.
  - Retries with attempt count and backoff on `WorkItem`.
  - Resuming items left `Processing` after a crash (lease expiry).
  - Cancellation propagated through `ParallelOptions`.
  - Per-step metrics in `ExecutionLog`.
  - Runner activation by name through DI rather than `Activator`.
- **Host:** `Ternary.Gears.Worker` becomes a runnable host. Its `Program.cs` uses
  `GearsAppBuilder.Create(args)` with service and CLI modes (as `IGearsAppBuilder.RunAsService`
  already models), and its appsettings follow Migrator's `ServiceOptions`, `GlobalProperties` and
  `WorkSteps` sections.
- **Later:** store workflows in the database. `WorkStep` is already an `IRecord`; add a
  `WorkflowDefinition` record and seed it from config.

## Phase 5: Ternary.Gears.WebApi, the Gears data source API

- References Gears.Core, `Ternary.Data.Api` and one `Ternary.Gears.Data.<P>`.
- `Program.cs`:
  - Register the Gears database (`UseGears<P>Database(configuration, "Gears")`).
  - `builder.Services.AddControllers().AddTernaryDataApi()`, then `app.UseTernaryDataApi()`.
  - This exposes `api/gears-db-record/{work-batch|work-item|execution-log|review-item}/...` through
    `DynamicController` without new code.
- Gears-specific controllers come later: queue status per step, retry/trigger, resolving review
  items, and `api/model-spec` (Ternary.Code export). Auth comes later.

## Phase 6: Ternary.Gears.Cli, code-first scaffolding

- A `dotnet tool` (`gears`) built on Ternary.Command, as `Core/CommandLine` already uses it.
  Project-only commands are detected the way Migrator does it (run inside a Gears project
  directory).
- **Command groups:**
  - `templates list|install|new`: `project`, `webapi`, `record`, `runner`, `worker`, `service`.
  - `spec export [--source|--assembly]`: code → JSON, via Ternary.Code's readers.
  - `spec generate <spec.json>`: JSON → code, via the generator.
  - `database create|delete|update|script`: wraps `IDataSourceBuilder`, porting
    `Core/CommandLine/Commands/DatabaseCommands.cs`.
  - `run`: worker or service mode.
- **`src/Ternary.Gears.Templates`:** `content/<Template>/.template.config/template.json`, modeled
  on Migrator's `content/`.
  - The project template references Gears.Core and a provider package, with a sample record
    interface, a runner and a worker.
  - The record template is the same output the spec generator emits, so the two stay consistent.
  - Packed as a template package and installed by `gears templates install`.

## Later (noted, not planned in detail)

- A UI that edits `ModelSpec` and saves it in the Gears database.
- Workflows in the database.
- External-source connectors through Gears `ExternalConnections`, using any Ternary.Data provider.
- An API-backed `IDataSource`.
- `MigrationSet` configuration (`Models/MigrationSets/IMigrationSet.cs`).

## Verification

- **Phase 1:** `dotnet test` on all Ternary.Data test projects (`--filter "Category!=Performance"`,
  Docker running) stays green, with new tests covering the attributes on each provider.
- **Phase 2:** the `Ternary.Code.Tests` round-trip and golden tests pass. Also run
  `gears spec export` against `Ternary.Data.Tests.Shared` models by hand.
- **Phase 3:** `dotnet build Ternary.Gears.slnx` succeeds, and Core's `.csproj` has no provider or
  test references. A test boots `GearsAppBuilder` on SqlLite and runs CRUD on `WorkItem` through
  `IGearsService`.
- **Phase 4:** integration tests on SqlLite with a sample two-step workflow (intake → transform):
  items flow through `OnSuccessSteps`; a failure takes `OnFailureSteps` and records an
  `ExecutionLog`; two worker instances never claim the same batch; a killed run resumes after lease
  expiry.
- **Phase 5:** `dotnet run` the WebApi on SqlLite, then CRUD `work-item` over HTTP (as in the
  Ternary.Data.Api smoke test).
- **Phase 6:** `dotnet pack` and install the tool. `gears templates new project -n Demo` builds;
  `gears spec export` then `gears spec generate` round-trips the scaffolded record; `gears database
  create` creates the SqlLite file.
