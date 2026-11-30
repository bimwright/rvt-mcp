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
