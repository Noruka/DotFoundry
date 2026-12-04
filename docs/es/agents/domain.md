# Documentación de dominio

[English](../../agents/domain.md) · **Español**

Cómo usan las skills de ingeniería la documentación de dominio de este repositorio al explorar el código.

## Antes de explorar, lee

- **`docs/README.md`**: índice de la documentación técnica (arquitectura, runtime, datos, interfaz, extensiones…). Lee los documentos del área en la que vas a trabajar.
- **`GLOSSARY.md`** en la raíz.
- **`docs/adr/`**: los ADR que toquen el área en la que vas a trabajar.

Si `GLOSSARY.md` o `docs/adr/` no existen, **sigue sin decir nada**. No señales que faltan ni propongas crearlos de antemano. La skill `/domain-modeling` (a la que se llega con `/grill-with-docs` y `/improve-codebase-architecture`) los crea cuando de verdad se fija un término o una decisión.

## Estructura

Repositorio de un solo contexto:

```
/
├── GLOSSARY.md
├── docs/
│   ├── README.md          ← índice de la documentación técnica
│   └── adr/
│       ├── 0001-….md
│       └── 0002-….md
└── src/
```

## Usa el vocabulario del glosario

Cuando lo que escribas nombre un concepto del dominio (en el título de una issue, una propuesta de refactorización, una hipótesis, el nombre de una prueba), usa el término tal como lo define `GLOSSARY.md`. No derives a sinónimos que el glosario evita expresamente.

Si el concepto que necesitas no está en el glosario, es una señal: o estás inventando un lenguaje que el proyecto no usa (replantéatelo) o hay un hueco real (anótalo para `/domain-modeling`).

## Señala los conflictos con decisiones

Las decisiones que van fechadas en `CLAUDE.md` y en `docs/` cuentan como ADR. Si lo que propones contradice una de ellas o un ADR, dilo de forma explícita en vez de pasarlo por alto:

> _Contradice ADR-0007 (o la decisión del 10/10/2026 sobre…), pero merece reabrirse porque…_
