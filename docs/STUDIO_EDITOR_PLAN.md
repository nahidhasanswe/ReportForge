# Plan: Editing Templates in the Preview Studio

Status: implemented. Monaco 0.58.0 is bundled and adds about 2.4 MB (less than first expected).

## 1. Goal

Edit a report's `.cshtml`, its layout, partials and CSS in the studio, save, and see the preview update,
without opening an IDE.

## 2. The security change to accept first

Templates are executable C#. Today the studio can only write sample JSON. With an editor, **anyone who can use
it can run any code on the server**, with the application's rights.

It also raises the cost of other flaws: a cross-site scripting bug anywhere in the host application could
drive the editor from a signed-in developer's browser. The studio's cross-site checks do not stop that.

| Rule | Detail |
| :--- | :--- |
| Off by default | New option `StudioAllowEditing = false` |
| Development only | In any other environment saving is refused, even with a policy |
| Same machine | As today, unless `StudioAllowRemoteAccess` is set |
| Visible | The studio shows an "editing enabled" badge, and every write is logged with file and user |

Production editing is left out on purpose. It would change live reports instantly, and a redeploy would
overwrite the edits. If it is needed later, it should be a separate decision with its own authorization policy.

## 3. What can be edited

| Files | Edit | Create |
| :--- | :--- | :--- |
| `.cshtml` reports, layouts, partials, `_ViewImports`, `_ViewStart` | Yes | Yes |
| `.css` | Yes | Yes |
| `.sample.json` | Yes (exists today) | Yes |
| `.js`, images, fonts, anything else | No | No |

Rename and delete are not in the first version.

## 4. Behaviour

- **Preview updates on save** (Ctrl/Cmd+S), not on each keystroke. Every compiled version of a template stays
  in memory until the app restarts, so compiling while typing would grow memory quickly.
- **Saving a broken template is allowed**, as in an IDE. The error is marked on its line in the editor.
- **No silent overwrites.** Each file is loaded with a version stamp (content hash). If the file changed on
  disk meanwhile, the save is refused and you choose: reload, or overwrite.
- **Unsaved edits are kept** per file when switching, and the browser warns before closing the tab.
- **Encoding and line endings are preserved**, so saving does not create noisy git diffs.
- There is no undo history on the server. Keep reports under git.

## 5. Editor component

| Option | For | Against |
| :--- | :--- | :--- |
| **Monaco (recommended)** | The VS Code editor; Razor, CSS and JSON highlighting; error markers | Adds several MB to the package |
| CodeMirror | Much smaller | No ready Razor highlighting; needs a JavaScript build step |
| Plain textarea | Nothing to add | No highlighting or line numbers |

Monaco's files would be bundled inside the package (no CDN, works offline). It gives colouring only, **not
C# IntelliSense**; that would need a language server and is out of scope.

## 6. Layout

```text
+------------------+--------------------------+----------------------+
| Files            | [Invoice.cshtml] [.css]  | HTML | PDF           |
|  Invoice/        |                          |                      |
|  _Layouts/       |  code editor             |  preview of the      |
|  _Assets/        |                          |  selected report     |
|                  |--------------------------|                      |
|                  |  sample JSON             |                      |
+------------------+--------------------------+----------------------+
```

The preview stays on the selected **report** while you edit its layout, partial or CSS. Panes are resizable.
With editing off, the studio looks as it does today.

## 7. Server changes

| Endpoint | Purpose |
| :--- | :--- |
| `GET api/files` | Editable files, including `_*` ones that the report list hides |
| `GET api/file?path=` | Content and version stamp |
| `POST api/file` | Save: path, content, expected version. 409 if the file changed |
| `POST api/file/new` | Create from a starter template; fails if the file exists |

All go through the existing access filter and path resolver, plus an extension allow-list, a size limit,
rejection of hidden and linked-outside files, and write-then-rename.

New code: `Preview/StudioFileService.cs`. Changed: `StudioEndpoints.cs`, `StudioAccessFilter.cs`,
`ReportForgeOptions.cs`, the studio page. Rendering, the catalog and the watcher need no changes.

## 8. Steps

| Step | Work | Done when |
| :--- | :--- | :--- |
| **0. Fix known studio issues** | Keep the "Saved to disk" message; pick the paper size from CSS `@page`; make Format JSON keep numbers as written (`25.00` currently becomes `25`) | Message stays after the file reload; the ticket opens at 80mm; formatting changes only whitespace |
| **1. File API** | Option, access rules, list, read, save, create | Tests: refused when off or outside Development, traversal and wrong types rejected, conflicts detected |
| **2. Editor** | Bundle Monaco, file tree, tabs, save | Editing a template, layout or CSS updates the preview |
| **3. Errors and safety** | Error markers, conflict dialog, unsaved warnings, new report | Browser tests cover each |
| **4. Documentation** | README section with the security warning; demo enables editing | A new developer can follow it |

Step 2 downloads Monaco from the npm registry. Its version, licence notice and package size are checked then.

This work goes before Phase 5 (packaging), because it changes what the package contains.

## 9. Decisions needed

| Decision | Proposed |
| :--- | :--- |
| Where editing is allowed | Development only |
| Editor | Monaco |
| Create new reports | Yes |
| Rename and delete | Later |
