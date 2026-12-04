# Domain documentation

**English** · [Español](../es/agents/domain.md)

How the engineering skills use this repository's domain documentation when exploring the code.

## Before exploring, read

- **`docs/README.md`**: index of the technical documentation (architecture, runtime, data, UI, extensions…). Read the documents for the area you are going to work on.
- **`GLOSSARY.md`** at the root.
- **`docs/adr/`**: the ADRs that touch the area you are going to work on.

If `GLOSSARY.md` or `docs/adr/` do not exist, **carry on without saying anything**. Do not flag that they are missing or propose creating them up front. The `/domain-modeling` skill (reached through `/grill-with-docs` and `/improve-codebase-architecture`) creates them when a term or a decision is actually settled.

## Structure

Single-context repository:

```
/
├── GLOSSARY.md
├── docs/
│   ├── README.md          ← technical documentation index
│   └── adr/
│       ├── 0001-….md
│       └── 0002-….md
└── src/
```

## Use the glossary vocabulary

When what you write names a domain concept (in an issue title, a refactoring proposal, a hypothesis, a test name), use the term as `GLOSSARY.md` defines it. Do not drift to synonyms the glossary explicitly avoids.

If the concept you need is not in the glossary, that is a signal: either you are inventing language the project does not use (reconsider it) or there is a real gap (note it for `/domain-modeling`).

## Flag conflicts with decisions

The dated decisions in `CLAUDE.md` and in `docs/` count as ADRs. If what you propose contradicts one of them or an ADR, say so explicitly instead of glossing over it:

> _Contradicts ADR-0007 (or the 2026-10-10 decision on…), but is worth reopening because…_
