## What changes

<!-- What the pull request does and why. Link the issue it closes: "Closes #123". -->

## How it was tested

<!-- Tests added or run, and browser walkthroughs in tests/e2e if screens changed. -->

## Checklist

- [ ] Tests pass locally (`dotnet test --project tests/DotFoundry.Tests`) with a PostgreSQL 18.
- [ ] `docs/` (English) and `docs/es/` (Spanish) are updated in this pull request, or nothing visible and no API changed.
- [ ] New UI texts have their Spanish translation in `Translations/*.es.json`.
- [ ] New error codes are in `docs/errors.md` and `docs/es/errors.md` (and in the analyzer if they apply).
- [ ] The title is a clear summary for the release notes, and breaking changes say here what an extension has to change
      (a maintainer adds the `breaking-change` label).
- [ ] New third-party dependencies are listed in `THIRD-PARTY-NOTICES.md` with their license.
