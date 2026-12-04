# Contributing to DotFoundry

Thanks for wanting to improve DotFoundry. The project is open source under the [MPL-2.0](LICENSE) license: improvements
to the framework are made here, in the public repository, so that they reach every instance. Extensions you write with
`DotFoundry.Sdk` are yours and do not need to be published.

Everyone taking part is expected to follow the [code of conduct](CODE_OF_CONDUCT.md).

## Before you start

- Questions and ideas go to [Discussions](https://github.com/Noruka/DotFoundry/discussions); bugs and concrete
  proposals to [issues](https://github.com/Noruka/DotFoundry/issues/new/choose).
- For a large change (a new feature, an SDK change, anything that touches the schema or security), open an issue first
  describing the problem and the proposal, so you do not work on something that will not fit.
- Security issues do **not** go in a public issue: follow [SECURITY.md](SECURITY.md).

## Setting up

Requirements: .NET 10 SDK, Docker (for the Aspire PostgreSQL) and, if you touch the UI, Node to build Tailwind.
The steps are in [docs/development.md](docs/development.md) (the technical documentation is in English, with a Spanish
translation in [docs/es/](docs/es/README.md)):

```bash
dotnet run --project src/DotFoundry.Host.AppHost      # PostgreSQL 18 and the web host
DOTFOUNDRY_TEST_PG="Host=localhost;Username=postgres;Password=postgres" dotnet test --project tests/DotFoundry.Tests
```

Every pull request runs the CI workflow (build, tests against PostgreSQL 18 and packing); it has to pass before the
pull request is merged. Run the tests locally first and, if you touch screens, the matching browser walkthroughs in
`tests/e2e`, which CI does not run.

## Code rules

The full rules are in [CLAUDE.md](CLAUDE.md) and [docs/](docs/README.md). The ones most often forgotten:

- Everything in the code is in English: identifiers, comments, messages, logs, tests, scripts, commit messages and pull
  requests. Comments explain why, not what.
- Every new UI string gets its Spanish translation in `Translations/*.es.json`.
- An extension references only `DotFoundry.Sdk`; whatever it needs is declared there.
- The UI uses only Blazor Blueprint components; no custom HTML or CSS apart from the theme.
- Schema changes are not destructive: `[Obsoleted]` plus an upgrade step.
- A new error code (`DFxxxx`) takes the next free one in its range and goes into `docs/errors.md` and `docs/es/errors.md`.
- **The documentation is updated in the same pull request** as the change it describes, in both languages: the English
  page in `docs/` and its Spanish twin in `docs/es/` (same file name). The "Keeping the documentation up to date" table
  in [docs/development.md](docs/development.md) says which document each change touches. If you cannot write one of the
  two languages, say so in the pull request and a maintainer will add it before merging.

## Pull requests

- One pull request per change, based on `master`, with a description of what changes and how you tested it.
- By submitting a pull request you agree that your contribution is published under the project's MPL-2.0 license (or
  MIT-0 if it is in `templates/` or `tests/Fixtures/`).
- Do not include secrets, real connection strings or customer data.
- The release notes are generated from the merged pull requests, so the title is the line readers will see: write it as
  a short summary of the change for whoever upgrades ("Add …", "Fix …"). A change that breaks the SDK for existing
  extensions says in the description what an extension has to change; a maintainer labels it `breaking-change`.
