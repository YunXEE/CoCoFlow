# Module: Localization

> Documentation baseline: `0.4.0` · Updated 2026-08-29

CoCoFlow depends directly on Unity's official
`com.unity.localization@1.5.9`. Localization remains a presentation module:
the pure Core assembly remains independent of Unity.
CoCoFlow requires Addressables directly. Installing Localization
does not change CoCoFlow Content's Direct/Addressables ownership contract.

## Runtime ownership

The `CoCoFlow.Localization` namespace includes diagnostics and
`UIWidgetLocalizedText`. The `CoCoFlow.Input` namespace includes
`InputPromptPresenter` for binding prompts and glyphs. These components
ship in `CoCoFlow.Runtime`.

Both extensions compile with UI. Install the [required integrations](DependencyMatrix.md)
before importing CoCoFlow, even if you only use the core assemblies.

## UIWidgetLocalizedText

The Widget references one `LocalizedString` and one `TMP_Text`. Enable
subscribes to `StringChanged`, Disable unsubscribes, and `ResetState()` requests
an immediate refresh. `SetArguments` replaces Smart String arguments, allowing
prompts such as `Press {binding}` to update in the current Screen.
Supplying new arguments also ends a previous `ClearPresentation()` suppression.
If no `LocalizedString` is configured, the Widget immediately displays the
current fallback and reports `MissingLocalizedString`; Reset and
Disable/Enable preserve that presentation.

`LastDiagnostic` distinguishes a missing target, missing LocalizedString,
invalid Table/Entry, load failure, and empty result. Every invalid result uses
the serialized fallback text and does not require the Screen to close and
reopen. If an asynchronous load fails while no `TMP_Text` target is configured,
the Widget reports `MissingTextTarget` without dereferencing the missing target
or throwing from its observation coroutine.

Localization does not own input binding selection. `InputPromptPresenter`
obtains the current display string and optional glyph from `InputReader`, then
passes the display string into this Widget.
