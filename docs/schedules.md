# Schedule inputs and rendered rows

`revit_create_schedule` accepts `phase` as a phase name or element ID string.
When omitted, a phase-aware schedule uses the active view's phase. If that view
has no valid phase, specify `phase`; creation fails with an explanation instead
of choosing a different project phase.

The `fields`, `filters` and `sortGroup` arguments are JSON array strings:

```json
{
  "category": "Rooms",
  "name": "Rooms by level",
  "phase": "New Construction",
  "fields": "[{\"parameterName\":\"Number\"},{\"parameterName\":\"Name\"},{\"parameterName\":\"Level\"}]",
  "filters": "[{\"fieldName\":\"Level\",\"operator\":\"equals\",\"value\":\"Level 1\"}]",
  "sortGroup": "[{\"fieldName\":\"Number\",\"ascending\":false}]"
}
```

Use names present in the active model. `category`, `parameterName`, `fieldName` and `phase`
are the document's actual Revit display names, which may be localized. For example, a
Chinese wall schedule uses `category="墙"` and `parameterName="族与类型"`; an English one
uses `category="Walls"` and `parameterName="Family and Type"`. Call
`revit_get_schedulable_fields` before adding a parameter field, and `revit_list_phases`
when the phase name is uncertain. A filter or sort field must be included in the schedule. ElementId fields accept a numeric ID or an unambiguous name
within the referenced element category; use an ID when a name is ambiguous.

`revit_update_schedule_field` takes JSON object strings: use
`fieldRef="{\"fieldName\":\"Level\"}"` and `changes="{\"hidden\":true}"`
to hide a filter column. `fieldIndex` is an alternative field reference; a plain
field name or number is not a JSON object.

Both create and apply-filter/sort accept boolean `ascending`, or string
`order` / `sortOrder` with `Ascending` or `Descending`. Conflicting directions
and invalid alias values are rejected.

`columnWidth` on `revit_add_schedule_field` and `revit_update_schedule_field` is
in millimeters and sets both the sheet and grid column widths. Their responses
return the width actually retained by Revit; `revit_get_schedule_definition`
reads the same sheet width in millimeters. `isTotal` maps to the real Revit
`DisplayType=Totals/Standard` property and is read back after writing;
`isPercentage` is read-only and derived from `FieldType`, not a boolean setter.
`displayType` also supports `Min`, `Max` and `MinMax` where Revit permits them.

Calculated (formula) fields cannot be created or edited through the Revit public
API: `AddField(ScheduleFieldType.Formula)` is rejected and `ScheduleField` exposes
no formula-text getter or setter (verified on Revit 2027). `type="formula"` in
`revit_create_schedule`/`revit_add_schedule_field` and the `formula` change key in
`revit_update_schedule_field` are rejected with this explanation; create formula
fields in the Revit UI. `revit_get_schedule_formulas` reports such fields with
`formulaTextAvailable=false` and, for percentage fields, their `percentageOf` and
`percentageBy` operands. Combined-parameter fields are authorable through
`ScheduleDefinition.InsertCombinedParameterField` (available since at least Revit
2022); use `type="combined"` with `segments` referencing schedulable parameter
names or IDs. A combined field needs at least two segments — Revit rejects
single-segment lists (`IsValidCombinedParameters=false`); use a parameter field
for a single parameter. Segments support `prefix`/`separator`/`suffix` only — the
Revit API exposes no truncation members in any version, so `truncated`/
`numberOfCharacters` are rejected on write and not reported on read.

`revit_get_schedule_data` reads rendered text through `ViewSchedule.GetCellText`.
`rows` preserves Revit body-row indices for pagination. The parallel `rowKinds`
array identifies `header`, `blank`, `text` and `data` rows; use this array when
counting data rows. `text` covers other native text-only rows, including group
labels, without claiming that every body row is an element.

## Sheet layout

`revit_set_schedule_appearance` sets how one schedule prints. Every argument is
optional, but at least one is required:

| Argument | Effect |
|---|---|
| `rowHeightMm` | Body row height. Sets `RowHeightOverride = All` then `RowHeight`. **Revit 2024+ only**; older versions reject the call before any edit. |
| `bodyTextSizeMm` | Text size of body rows. |
| `headerTextSizeMm` | Text size of the column header. |
| `titleTextSizeMm` | Text size of the schedule title. |
| `columnWidths` | JSON object of the schedule's own field name to width in mm, e.g. `{"Mark":74}`. Names are matched case-insensitively against `ScheduleField.GetName()`. |

A requested text size reuses any `TextNoteType` whose `TEXT_SIZE` is within
0.01 mm; otherwise the default text type is duplicated, the copy's `TEXT_SIZE` is
set, and the copy is named `Schedule Body {mm}mm` (or the localized form when
that name is taken). Revit can retain a different size than requested, in which
case the response carries a warning. An unknown column name fails the whole call
and lists the available field names, so a typo never leaves a partial edit. The
response returns the width, size and row height Revit actually retained.

`revit_split_schedule` splits one schedule across sheets by body rows:

```json
{ "scheduleName": "Door Schedule", "rowCounts": [12, 12, 8] }
{ "scheduleName": "Door Schedule", "rowsPerSegment": 10, "segmentCount": 3 }
{ "scheduleName": "Door Schedule", "merge": true }
```

`rowCounts` must sum to the schedule's current body row count, which the error
message reports when it does not. With `rowsPerSegment` + `segmentCount` the last
segment takes the remainder. `merge=true` merges every segment back into one.
Segment heights come from `GetScheduleHeightsOnSheet()` — title + column header +
rows × row height — and are returned per segment in mm; when the schedule has no
uniform row height the value is derived from its rendered rows and the response
warns that the heights are estimates. A schedule filtered by sheet cannot be
split. The whole layout change runs in one transaction, so a failure never leaves
a half-split schedule.

`revit_place_schedule_on_sheet` takes an optional `segmentIndex` (default 0) for
a split schedule and returns `segmentIndex` and `segmentCount`. An index beyond
the split fails and names how many segments exist. Placing the same schedule
segment on the same sheet twice returns the existing `schedule_instance_id`
instead of creating a duplicate.

Real-model acceptance for all three tools is the project owner's: the handlers
are covered by seam-driven unit tests, not by a Revit run.
