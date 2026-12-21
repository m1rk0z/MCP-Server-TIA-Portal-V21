# Tool reference

44 tools. Arguments marked **required** must be present; everything else has a
default. Tools marked **writes** are refused when the server runs with
`--read-only`.

Every tool returns JSON as a single text content block.

---

## Session

Nothing else works until there is a session. Start with `tia_instances`, which
attaches to nothing and therefore raises no dialog.

### `tia_instances`
Running TIA Portal instances and the project open in each.

Returns `pid`, `project_path`, `mode`, `has_project` per instance.

### `tia_attach`
Attach to a running instance and hold the session.

| argument | type | |
|---|---|---|
| `pid` | integer | process id; omit for the first instance with a project open |

**This is the one manual confirmation.** Whoever is at TIA Portal accepts once,
and the session then holds for the life of the server process. Do not detach and
re-attach between operations — each round trip costs that person another click.

### `tia_open_project` — *writes*
Open a project file in a new instance.

| argument | type | |
|---|---|---|
| `path` | string | **required** — `.ap21`, `.zap21`, … |
| `with_ui` | boolean | default `false` (headless: faster, no dialog, nothing on screen) |

### `tia_session`
Session state, plus which folder the Openness assemblies were loaded from and
where else the server looked. First thing to check when something will not load.

### `tia_detach`
Release the session. TIA Portal stays open; a project opened headless by this
server closes with it.

### `tia_save` — *writes*
Save the project. Nothing else saves implicitly.

### `tia_compile` — *writes*
Compile and return the message tree, flattened with nesting depth.

| argument | type | |
|---|---|---|
| `target` | string | device or software name; `*` (default) for all |

Returns `state`, `errors`, `warnings` and every message with `state`, `text`,
`path`. Warnings with no text are reported with the object that raised them —
otherwise they are impossible to find.

---

## Project

### `tia_devices`
Every device: type, order number, firmware, hosted software, and network nodes
with their subnet.

Type, order number and firmware are read from the `DeviceItem`s, not from the
`Device` — on the `Device` they always come back null.

### `tia_browse`
Walk the object model.

| argument | type | |
|---|---|---|
| `path` | string | empty for the project root |
| `attributes` | boolean | default `false` |

Path segments are separated by `/`. Each segment is a **property name**, or an
**element name** when you are standing on a collection, or `[n]` for an index.

Two shortcuts reach software objects, which are services rather than properties
and are otherwise unreachable:

```
Hmi/HMI_RT_1/ScreenFolder/Screens
Plc/PLC_1/BlockGroup/Blocks
Devices/HMI_1/DeviceItems/[1]
```

Returns `items` (when standing on a collection, capped at 500), `properties`
(the navigable ones), and optionally `attributes`.

### `tia_get_attributes`
Every readable attribute of the object at the end of the path.

| argument | type | |
|---|---|---|
| `path` | string | **required** |

Openness publishes no single list of attribute names — they are read off the
live object via `GetAttributeInfos()`. So this is also the tool for finding out
what an object actually exposes.

### `tia_set_attributes` — *writes*

| argument | type | |
|---|---|---|
| `path` | string | **required** |
| `values` | object | **required** — name/value pairs |

Values are coerced to the attribute's declared type before writing, since JSON
only carries numbers and strings. Attributes that refuse the write are reported
individually rather than failing the whole call.

Many attributes are read-only. An HMI tag's `LogicalAddress` is the one you will
hit first: the route there is `hmi_export_tags` → edit the XML →
`hmi_import_tags`.

---

## HMI — both families

### `hmi_panels`
The panels in the project, each with its family. **Ask this first** — the two
families differ enough that the answer changes what else will work.

Returns `panel`, `device`, `family` (`classic` | `unified`), `family_label`.

### `hmi_info`
Fact sheet: device type, counts, every readable attribute, and `notes` spelling
out what this family can and cannot do.

| argument | type | |
|---|---|---|
| `panel` | string | omit when there is only one |

### `hmi_screens`

| argument | type | |
|---|---|---|
| `names` | array | restrict to these screens; empty means all |
| `details` | boolean | default `false` |

Without `details` you get names and folders — because on classic WinCC that is
genuinely all the object model holds. `GetAttributeInfos()` on a screen returns
exactly one attribute, `Name`.

With `details: true` each matching screen is exported to a temporary file, and
`number`, `width`, `height`, `background` and the screen item count are read out
of the XML, which is the only place they exist. That is one export per screen,
so narrow it with `names` on a large panel.

On Unified `details` is ignored: those are live properties there.

### `hmi_export_screens` — classic only
One XML per screen.

| argument | type | |
|---|---|---|
| `out_dir` | string | **required** — created if missing |
| `names` | array | empty means all |
| `with_defaults` | boolean | default `true` |

`with_defaults` writes the default values too. That is the export you want if
the file is going back in — a lean export loses attributes the import then
cannot restore.

Names that match nothing are reported in `errors` rather than silently ignored.

### `hmi_import_screens` — classic only, *writes*

| argument | type | |
|---|---|---|
| `files` | array | paths of XML files |
| `dir` | string | instead of `files` |
| `pattern` | string | inside `dir`, default `*.xml` |
| `folder` | string | destination screen folder, created if missing; empty = root |
| `overwrite` | boolean | `true` = `Override` (default), `false` = `None` |
| `keep_safe` | array | screens that must never be touched |

**`keep_safe` is the important one.** Openness cannot regenerate alarm views or
trend views, so a screen containing one is built by hand in TIA — and an
`Override` import deletes it without asking. List those screens and they are
skipped, with the skip reported in `protected`.

**Stops at the first failure.** An XML rejected for schema reasons can take the
TIA Portal process down. The result carries `stopped_on_first_error` and what
had been imported up to that point.

`Override` and `None` are the only two options screens accept.
`RenameOnConflict` belongs to a different enum, so a screen number collision has
no API remedy — avoid it by numbering.

### `hmi_delete_screens` — *writes*

| argument | type | |
|---|---|---|
| `names` | array | screens to delete |
| `keep_safe` | array | refused rather than deleted |

Names that match nothing come back in `not_found`.

### `hmi_tag_tables`
Tag tables with folder and tag count.

### `hmi_tags`

| argument | type | |
|---|---|---|
| `contains` | string | case-insensitive filter |
| `limit` | integer | default 500, `0` = no limit |
| `details` | boolean | default `true` |

Same story as screens: a classic tag exposes only `Name` through the object
model. With `details` (on by default) the server exports each table **once** and
reads `address`, `length`, `coding`, `data_type`, `hmi_data_type`, `connection`,
`acquisition_cycle` and `comment` out of it — so the cost is one export per
table, not one per tag.

```json
{ "name": "Motore_1.Comando", "table": "TAG_MOTORI",
  "address": "%DB10.DBW240", "data_type": "Word", "hmi_data_type": "UInt",
  "connection": "PLC", "acquisition_cycle": "1 s",
  "comment": "Comando motore 1" }
```

Note where those come from in the export: `address`, `length` and `coding` are
in `AttributeList`, while `data_type`, `connection` and `acquisition_cycle` are
in `LinkList` — they are references to other objects, not values.

### `hmi_export_tags`

| argument | type | |
|---|---|---|
| `out_dir` | string | **required** |
| `names` | array | tables; empty means all |

Classic writes one XML per table. Unified exports the whole tag collection into
the folder — that is the shape of its API, not a choice made here.

### `hmi_import_tags` — *writes*

| argument | type | |
|---|---|---|
| `files` / `dir` / `pattern` | | as in `hmi_import_screens` |
| `overwrite` | boolean | default `true` |

Classic re-imports each table **into the folder it already lives in**; importing
into the root instead would create a second table with the same name.

This is the supported way to change a tag address: export, rewrite
`<LogicalAddress>`, import back.

### `hmi_text_lists`, `hmi_export_text_lists`, `hmi_import_text_lists`
Text lists are the only way to show a word instead of a number. Without one, a
value can only be coloured.

### `hmi_connections`
Connections to the PLCs with every driver parameter.

### `hmi_alarms` — Unified only
Discrete alarms, analog alarms and alarm classes, each with all its attributes.

On a classic panel this returns an explanation, not an empty list: the
`HmiTarget` model contains no alarm composition at all. See
[HMI-FAMILIES.md](HMI-FAMILIES.md).

---

## HMI — Unified only

### `hmi_create_screen` — *writes*

| argument | type | |
|---|---|---|
| `name` | string | **required** |
| `number` | integer | screen number |

### `hmi_screen_items`

| argument | type | |
|---|---|---|
| `screen` | string | **required** |

Every object in the screen with its type and all readable attributes.

### `hmi_create_screen_item` — *writes*

| argument | type | |
|---|---|---|
| `screen` | string | **required** |
| `item_type` | string | **required** — e.g. `HmiRectangle` |
| `item_name` | string | **required** |
| `attributes` | object | set immediately after creation |

The type is resolved by name against the Unified assembly and created through
the generic `ScreenItems.Create<T>()`, so every type in the library is reachable
without this server enumerating them. Attributes that are refused are reported
one by one; the object still gets created.

### `hmi_item_types`

| argument | type | |
|---|---|---|
| `contains` | string | filter on the type name |

Works **without an attached project** — it reads the installed assemblies. Handy
for checking what is available before you commit to a design.

---

## PLC — reading

Nothing in this section modifies the project.

### `plc_list`
PLCs with block and tag counts.

### `plc_blocks`

| argument | type | |
|---|---|---|
| `plc` | string | omit when there is only one |
| `contains` | string | filter on the name |
| `kind` | string | `OB`, `FB`, `FC`, `GlobalDB`, `InstanceDB` |
| `limit` | integer | default 500 |

Name, type, number, group, language, consistency, know-how protection, last
modified.

### `plc_export_blocks`

| argument | type | |
|---|---|---|
| `out_dir` | string | **required** |
| `names` | array | blocks to export |

Know-how protected blocks cannot be exported and are reported as such rather
than raising.

### `plc_compare_online`

| argument | type | |
|---|---|---|
| `plc` | string | omit when there is only one |
| `include_identical` | boolean | also list identical objects, default false |
| `limit` | integer | default 500, 0 means no limit |
| `pc_interface` | string | PG/PC interface of the TIA machine (part of its name) |
| `mode` | string | connection mode, default `PN/IE` |

Online/offline compare done by TIA Portal itself (Openness `CompareToOnline`):
the project's PLC software against the CPU, S7-1200/1500 included. Returns a
summary by state and the objects that are not identical, with their path:
`ObjectsDifferent`, `LeftMissing` (only in the CPU), `RightMissing` (only in the
project), and folders whose own state differs. Left is the project, right the CPU.

TIA goes online with the connection stored in the project; when there is none,
or it does not reach the CPU from this machine, it uses the PG/PC interface in the
CPU's subnet (or the one named with `pc_interface`). That setting stays in memory,
the project is not saved. If the CPU was offline it goes back offline at the end. A CPU protected by a read access password must be put online
by hand first. Nothing is downloaded, uploaded or saved.

### `plc_tag_tables`, `plc_tags`
Tables and tags with absolute address and data type. Use them to check what an
HMI tag actually points at.

### `plc_export_sources`

| argument | type | |
|---|---|---|
| `plc` | string | omit when there is only one |
| `out_dir` | string | **required** |
| `names` | array | blocks and data types |

Text sources generated by TIA Portal, one file per object: `.scl` for SCL,
`.awl` for STL, `.db` for data blocks, `.udt` for data types. LAD, FBD and GRAPH
blocks have no text source and are reported in `errors`: use `plc_export_blocks`
for those.

### `plc_export_tag_tables`

| argument | type | |
|---|---|---|
| `out_dir` | string | **required** |
| `names` | array | tables; empty means all |

One XML per table.

### `plc_types`, `plc_export_types`
The PLC data types (UDT) with group, consistency and know-how protection, and
their export to XML — `out_dir` **required**, `names` empty means all.

---

## PLC — importing into the offline project

These four are the only PLC tools that write, and they write to the **offline
project in memory** only. Nothing is compiled, saved or downloaded: run
`tia_compile`, read the result, then `tia_save`. The download to the CPU is done
by a person in TIA Portal.

A PLC block overwritten by mistake is a plant standing still, so the rules are
stricter than on the HMI side:

- `overwrite` defaults to **false**. An object that already exists is refused,
  with the reason, unless you ask for it to be replaced.
- An object that is know-how protected, or listed in `keep_safe`, is never
  replaced.
- Every import is refused while TIA Portal is online with the CPU.
- The server reads each file first: an XML that is not the expected kind of
  export, or whose object name cannot be read, never reaches TIA Portal.
- The batch stops at the first failure (`stopped_on_first_error`), as an XML
  rejected for schema reasons can take TIA Portal down.
- An existing object is replaced in the group where it already is; `group` only
  places new objects.

Export the current object before replacing it. That export is the only way back.

All four return `imported`, `refused`, `failed`, the imported objects, the
`refusals` with their reason, and `errors`.

### `plc_import_blocks` — *writes*

| argument | type | |
|---|---|---|
| `plc` | string | omit when there is only one |
| `files` | array | SimaticML XML files, as written by `plc_export_blocks` |
| `dir` / `pattern` | string | instead of `files`; pattern default `*.xml` |
| `overwrite` | boolean | default `false`; `true` = `ImportOptions.Override` |
| `group` | string | block group for new blocks, created if missing |
| `keep_safe` | array | blocks that must never be touched |

Each imported block comes back with its `number` and `consistent`.

### `plc_import_sources` — *writes*

| argument | type | |
|---|---|---|
| `files` | array | `.scl`, `.awl`, `.db`, `.udt` |
| `dir` / `pattern` | string | instead of `files`; `pattern` is required with `dir` |
| `overwrite` | boolean | default `false` |
| `keep_source` | boolean | keep the external source in the project, default `false` |
| `keep_safe` | array | blocks and types that must never be touched |

Adds each file as an external source and generates the blocks and types it
declares. Generation **replaces** objects of the same name without asking, so
the server reads the declarations in the file (`FUNCTION_BLOCK`, `FUNCTION`,
`DATA_BLOCK`, `ORGANIZATION_BLOCK`, `TYPE`) and refuses the file when any of them
exists and `overwrite` is false. A file with no readable declaration is refused.

### `plc_import_tag_tables` — *writes*
Same arguments as `plc_import_blocks`. An existing table is replaced as a whole.

### `plc_import_types` — *writes*
Same arguments as `plc_import_blocks`. Import a type before the blocks that use
it. Replacing a type makes every block and DB that uses it inconsistent until the
next compile.

---

## Errors

A tool that is misused returns a normal result with `isError: true` and an
explanation, not a JSON-RPC error — so the model can read it and correct itself.
JSON-RPC errors are reserved for protocol-level problems.

Failures inside a batch (one screen out of two hundred) are reported per item in
`errors`, alongside what did succeed. A partial result is still a result.

---

## PLC — safe import

`plc_import` takes a whole set of files at once — tag tables, data types and
blocks as SimaticML XML, and sources (`.scl`, `.awl`, `.db`, `.udt`) — and plans
before it touches anything. The four import tools above stay as they are; for
anything bigger than one file, use this one.

> **Status:** the plan, the ordering and the checks run on the same code as
> the offline tests; the apply path (backup, archive, transaction, rollback
> check) compiles against Openness V15.1, whose API has every member it uses,
> but has **not yet been exercised on a live TIA Portal**. Try it on a copy of
> the project first.

**The plan** (`plc_import_plan`, or `plc_import` without `apply`) changes nothing
and lists every file with its step number, `action` (`create`, `replace`, `skip`,
`refuse`) and the reason:

- **Order**: tag tables, data types, FB/FC and code sources, OB, global DBs,
  instance DBs. Inside each group, what is used comes before what uses it (a
  type before the type that contains it, an FB before the FC that calls it).
- **Refused**: objects in `keep_safe`; know-how protected objects; F-blocks
  (safety program), in the file or in the project; objects already in the
  project without `overwrite=true`; an external source of the same name without
  `overwrite=true`; and, with `base_dir`, objects **changed in TIA Portal after
  that export** — the server exports the current object and compares it with its
  file in `base_dir` (export date ignored), because importing over it would lose
  that change.
- **Skipped**: instance DBs already in the project. TIA regenerates them from
  their FB at the next compile.
- Two files declaring the same object stop the import.

**Apply** (`plc_import` with `apply=true`) runs only if nothing is refused, or
with `partial=true`. Then, in this order:

1. every object that will be replaced is exported to `backup_dir` (default
   `_tia-mcp-backup\<time>` next to the first file); if a backup fails, nothing
   is imported;
2. with `archive=true`, the project is archived there (`.zap`). The archive holds
   the last **saved** state of the project;
3. the files are imported inside **one Openness transaction** (`ExclusiveAccess`
   + `Transaction`): at the first failure the project rolls back to where it
   was. The rollback is then **checked**: created objects must be gone and
   replaced objects must match their backup; `rolled_back` is true only if the
   check passes, otherwise `rollback_check` lists what is not back. `rollback_available` in the plan says whether this TIA Portal version
   offers transactions; without them the import stops at the first failure and
   the backups are the way back;
4. a line is appended to the import log, `%ProgramData%\TiaMcp\import-log.jsonl`
   (or `%LocalAppData%` if that is not writable): time, user, project, files,
   result, rollback, backup and archive.

### `plc_import_plan`

| argument | type | |
|---|---|---|
| `plc` | string | omit when there is only one |
| `files` | array | XML exports and sources, mixed |
| `dir` / `pattern` | string | instead of `files`; pattern default `*` (every `.xml` and source file) |
| `overwrite` | boolean | plan to replace existing objects, default `false` |
| `group` | string | group for new XML objects |
| `keep_safe` | array | objects that must never be touched |
| `base_dir` | string | the export the files were made from |

Read only: works with `--read-only`.

### `plc_import` — *writes*

The arguments of `plc_import_plan`, and:

| argument | type | |
|---|---|---|
| `apply` | boolean | `false` (default) = plan only, `true` = import |
| `partial` | boolean | import the accepted files even if others are refused, default `false` |
| `archive` | boolean | archive the project before importing, default `false` |
| `backup_dir` | string | where the backups go |

Returns the plan, `applied`, `imported`, `done`, `failed_step`, `rolled_back`,
`backup_dir`, `backed_up`, `archive` and `log`. Nothing is compiled or saved:
run `tia_compile`, then `tia_save`.

---

## PLC — offline analysis

These two read exported files only. They need no TIA Portal and no attach.
They read the SimaticML of V14 and later (`SW.Blocks.*`, `SW.Types.*`) and of
V13 (`SW.CodeBlock`, `SW.DataBlock`), and the text sources. Checked on a real
V13 export of 462 files (blocks, instance DBs, sources and tag tables).

### `plc_where_used`

| argument | type | |
|---|---|---|
| `dir` | string | **required**; folder of exported files, subfolders included |
| `name` | string | **required**; block, data type, tag table or PLC tag |
| `transitive` | boolean | also everything affected indirectly, default `true` |

Returns `uses`, `used_by` and `affected_by_a_change` (with `distance`). A PLC tag
returns the objects that use it and its `tag_table`. References are found by
name: calls (`CallInfo`), instances, data types of members, global accesses in
LAD/FBD/SCL networks, and quoted names in sources. Indirect accesses (pointers,
`ANY`, absolute addresses) are not seen.

### `plc_change_severity`

| argument | type | |
|---|---|---|
| `old` | string | **required**; file or folder before the change |
| `new` | string | **required**; file or folder after the change |
| `limit` | integer | default 500, 0 = no limit |

Compares **interfaces**, not lines, and ranks each changed object:

| severity | when |
|---|---|
| `HmiBreaking` | a Breaking change on a member visible to the HMI (`ExternalAccessible` not off) of a DB, data type or FB — nothing recompiles the HMI, so nothing will flag it |
| `Breaking` | member removed, renamed or retyped; object renamed, renumbered or removed; member added to a standard (not optimized) block; memory layout changed |
| `Additive` | member added to an optimized block, or new object |
| `Behavioral` | logic, start values, temporary or constant variables |
| `Cosmetic` | comments, titles, version header, layout |

Folders are paired by object name. Breaking changes list the objects `affected`
in the new folder. Sorted from the most severe; `counts` gives the totals.
