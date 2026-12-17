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

Use names present in the active model. `category`, `parameterName`, `fieldName`
and `phase` are the document's actual Revit display names, which may be
localized. Call `revit_get_schedulable_fields` before adding a parameter field,
and `revit_list_phases` when the phase name is uncertain. A filter or sort field
must be included in the schedule. ElementId fields accept a numeric ID or an
unambiguous name within the referenced element category; use an ID when a name
is ambiguous.

`revit_update_schedule_field` takes JSON object strings: use
`fieldRef="{\"fieldName\":\"Level\"}"` and `changes="{\"hidden\":true}"`
to hide a filter column. `fieldIndex` is an alternative field reference; a plain
field name or number is not a JSON object.

Both create and apply-filter/sort accept boolean `ascending`, or string
`order` / `sortOrder` with `Ascending` or `Descending`. Conflicting directions
and invalid alias values are rejected.

`columnWidth` on `revit_add_schedule_field` and `revit_update_schedule_field` is
in millimeters and sets both `SheetColumnWidth` and `GridColumnWidth`. Their
responses return the width retained by Revit; `revit_get_schedule_definition`
reads `SheetColumnWidth` in millimeters. `isTotal` maps to
`DisplayType=Totals/Standard` (checked via `ScheduleField.CanTotal()`) with
readback; `isPercentage` is read-only and derived from `FieldType`.
`displayType` also supports `Min`, `Max` and `MinMax` where Revit permits them.

Calculated (formula/percentage) fields cannot be created or edited through the
Revit public API: `type="formula"` and the `formula` change key are rejected
with an explanation. `revit_get_schedule_formulas` reports calculated fields
with `formulaTextAvailable=false` and, for percentage fields, their
`percentageOfFieldName` and `percentageByFieldName` operands. Combined-parameter
fields require at least two segments (`prefix`/`separator`/`suffix` only;
`truncated`/`numberOfCharacters` are rejected on write and not emitted on read).

`revit_get_schedule_data` reads rendered text through `ViewSchedule.GetCellText`.
`rows` preserves Revit body-row indices for pagination. The parallel `rowKinds`
array identifies `header`, `blank`, `text` and `data` rows; use this array when
counting data rows. `text` covers other native text-only rows, including group
labels, without claiming that every body row is an element.

## On-sheet appearance and segmented placement

- `revit_set_schedule_appearance` sets body `rowHeightMm` (Revit 2024+; earlier
  versions refuse before opening a transaction), `bodyTextSizeMm`,
  `headerTextSizeMm`, `titleTextSizeMm` (reusing an existing `TextNoteType`
  matching size and default font/bold/italic style within 0.01 mm, or
  duplicating the default text type), and `columnWidths` (JSON object mapping
  localized schedule field names to mm). Every change is validated before edit
  and read back before commit.
- `revit_place_schedule_on_sheet` accepts `segmentIndex` (default `0`, Revit
  2022.1+ for non-zero segments) and returns `segmentIndex` and `segmentCount`.
  Re-placing a segment already on the target sheet returns the existing
  `schedule_instance_id` and its actual coordinates (`already_present: true`)
  without opening a transaction or creating a duplicate.
