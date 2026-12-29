# Style

## Code

- C# with file-scoped namespaces, nullable enabled, records for data, static classes for stateless logic.
- One project and flat files until size demands more. Prefer the platform over a package.
- Known limits are marked `shortcut: <limit>, <when to upgrade>`.

## Comments

- Avoid comments; write one only where the code would be read wrong without it, 1-3 lines.
- A member that needs one gets the standard doc comment: C# `/// <summary>`, with `<param>` and `<returns>` only when not obvious.
  In other languages: Python docstring, JSDoc, Javadoc; an SQL object gets a `--` header with what it is and one call example.
- Rationale, history and rejected options go to `.github/`, never into the source. Existing comments are in Russian.

## Communication

- Russian, short, result first. Say plainly what was not checked.
- For design choices show a few options with a recommendation and let the owner pick.
- The design direction is the style of Zenmoney (owner's choice, 2026-12-28), light and dark, Segoe UI. It replaced "Маршрут" (`design/concepts/1-flow`).
