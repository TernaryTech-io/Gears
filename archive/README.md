# Archive

The partial port of the FirstCitizens.Migrator work engine (`src/Ternary.Gears.Core`,
`src/Ternary.Gears.Worker`), the placeholder CLI, and the old worker-engine roadmap
(`docs/ROADMAP.md`). Kept for reference; nothing here is built.

The work engine is rebuilt in `Ternary.Gears.Runtime` in Phase 7 of `../docs/PLAN.md`, which
carries over ROADMAP Phase 4's design and its bug list (`WorkerBase` never assigns
`_gearsService`/`_serviceBase`; `WithOnSuccessStep`/`WithOnFailureStep` are reversed).
