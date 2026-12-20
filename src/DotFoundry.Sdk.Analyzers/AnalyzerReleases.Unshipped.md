; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
DF0003 | DotFoundry | Error | Name is not snake_case
DF0050 | DotFoundry | Error | Table extension field with a name of the extended table
DF0070 | DotFoundry | Error | [AutoIncrement] outside an int primary key
DF0071 | DotFoundry | Error | DelayedInsert outside a list or card page
DF0080 | DotFoundry | Error | [Key] in a setup table
DF0081 | DotFoundry | Error | [NumberSeries] on an invalid field
DF0092 | DotFoundry | Warning | Message without translation
DF0121 | DotFoundry | Warning | API not available to extensions
DF0130 | DotFoundry | Error | [MaxLength] on an invalid field
DF0131 | DotFoundry | Error | [MinValue]/[MaxValue] on an invalid field
DF0132 | DotFoundry | Error | [DecimalPlaces] on an invalid field
DF0133 | DotFoundry | Error | [NotBlank] or [BlankZero] on an invalid field
DF0135 | DotFoundry | Error | TestField with the field name as an argument
DF0170 | DotFoundry | Error | Invalid extensible enum
DF0173 | DotFoundry | Error | Invalid enum extension
DF0250 | DotFoundry | Error | Report without a valid [Report]
DF0257 | DotFoundry | Error | Excel export or import outside a list page
DF0258 | DotFoundry | Error | CopyWithCompany on a table that is not per company
DF0281 | DotFoundry | Error | [NoChangeLog] where it does nothing
DF0290 | DotFoundry | Error | Invalid extension dependency
DF0192 | DotFoundry | Warning | CommitAsync while records are being saved
DF0193 | DotFoundry | Warning | ForUpdate on an aggregate
DF0480 | DotFoundry | Error | Unknown icon
DF0481 | DotFoundry | Warning | Icon written as text
DF0482 | DotFoundry | Error | Invalid icon file
DF0580 | DotFoundry | Info | Table field without a tooltip
