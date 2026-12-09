# Warden database code generators

Warden's database layer keeps handwritten SQL per provider (`BACKEND_ARCHITECTURE.md`): every provider folder has
its own `Queries/` and `Implementations/`. These scripts write that code once from a single table and entity list, so
the four providers cannot drift. Their output is committed as plain C#, reviewed like any other code; the scripts are
kept so a schema change can be made in one place.

| Script | Writes |
|---|---|
| `schema.py` | `src/PepperX.Warden.Core/Database/{Provider}/Queries/{Provider}SchemaQueries.cs` (the migrations) |
| `entities.py` | Models, `Database/Interfaces`, `Database/Converters`, and each provider's identity `Queries/` and `Implementations/` |
| `accounting.py` | Each provider's audit and request history `Queries/` and `Implementations/` (W6); their models, interfaces, converters, and filter helpers are handwritten |
| `containers.py` | Each provider's frontend container and RESP index mapping `Queries/` and `Implementations/` (W7); their models, interfaces, and converters are handwritten |

Run from anywhere, passing the repository root:

```sh
python3 tests/warden/codegen/schema.py .
python3 tests/warden/codegen/entities.py .
python3 tests/warden/codegen/accounting.py .
python3 tests/warden/codegen/containers.py .
sed -i '' 's/"_global"/AuthzScopes.Global/' src/PepperX.Warden.Core/Database/*/Implementations/*.cs
```

`entities.py`, `accounting.py`, and `containers.py` check every column it maps against the SQLite migration and fails on a mismatch. Released migrations
are never edited: a schema change after a release is a new migration in `schema.py`, and the matrix suites
(`Test.Automated --suite WardenDatabase,WardenIdentity --provider <name>`) must pass on all four providers.
