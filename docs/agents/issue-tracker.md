# Issue tracker: local Markdown

**English** · [Español](../es/agents/issue-tracker.md)

The issues and specifications of this repository are Markdown files in `.scratch/`.

## Conventions

- One feature per folder: `.scratch/<feature-slug>/`
- The specification is `.scratch/<feature-slug>/spec.md`
- Implementation issues go one per file in `.scratch/<feature-slug>/issues/<NN>-<slug>.md`, numbered from `01`; never a single file with all of them
- The triage state is a `Status:` line at the top of each issue (the values are in `triage-labels.md`)
- Comments and history are appended at the end of the file, under a `## Comments` heading

## When a skill says "publish to the issue tracker"

Create a new file in `.scratch/<feature-slug>/` (and the folder, if it does not exist).

## When a skill says "fetch the relevant ticket"

Read the file at the given path. The user usually passes the path or the issue number.

## Wayfinding operations

Used by `/wayfinder`. The **map** is one file and each **child ticket** is another file.

- **Map**: `.scratch/<effort>/map.md` (with the Notes / Decisions-so-far / Fog sections).
- **Child ticket**: `.scratch/<effort>/issues/NN-<slug>.md`, numbered from `01`, with the question in the body. A `Type:` line gives the type (`research`/`prototype`/`grilling`/`task`) and a `Status:` line says `claimed`/`resolved`.
- **Blockers**: a `Blocked by: NN, NN` line at the top. A ticket is unblocked when every ticket it lists is `resolved`.
- **Frontier**: look in `.scratch/<effort>/issues/` for open, unblocked and unclaimed files; the lowest number wins.
- **Claim**: set `Status: claimed` and save before starting.
- **Resolve**: add the answer under an `## Answer` heading, set `Status: resolved` and add a reference (summary and link) in Decisions-so-far of `map.md`.
