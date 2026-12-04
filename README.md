# maui-shell-modalpopping-cancel-loop-repro

In a `Shell` with a page pushed under a modal page, a `Window.ModalPopping` handler that sets `Cancel = true` makes `ShellSection` call `PopModalAsync` again and again. One `PopModalAsync()` or `GoToAsync("..")` raises `ModalPopping` once per retry and never returns while the handler keeps canceling. The loop is synchronous: the `hang` leg shows the call never returns to its caller, so in an app the UI thread spins and the app freezes.

## Run locally

```sh
dotnet run -c Release -- bug [pop|goto-dotdot|hang]         # reproduces the bug
dotnet run -c Release -- control [pop|goto-dotdot|hang]     # clean
dotnet run -c Release -- workaround [pop|goto-dotdot|hang]  # clean
```

The scenario defaults to `pop`. A leg exits 0 when it matches its expectation. The `bug` leg expects the loop.

## Observed vs expected

- Observed (`bug`, `pop` and `goto-dotdot`): the handler cancels the first 100 events, yet one pop request raises `ModalPopping` 101 times. The pop only succeeds once the handler stops canceling. (`hang`): the handler always cancels. `PopModalAsync` is called on a dedicated background thread and has not returned after 3 s (`callReturned=False`), while `ModalPopping` fires millions of times in those 3 s (14,036,337 in CI).
- Expected: one `ModalPopping` event, the cancel is honored and the modal stays (`modalPopping=1 modal=1`), as in the control leg.

## Versions

- .NET SDK 11.0.100 (`global.json`), `net11.0`
- Microsoft.Maui.Controls 11.0.10
- The loop is still on main (`67775c7e`): [ShellSection.cs#L464-L490](https://github.com/dotnet/maui/blob/67775c7e04193b7f14d2e6ef92a1b7527635e0bf/src/Controls/src/Core/Shell/ShellSection.cs#L464-L490).
- Public APIs only; a console app with an inline dispatcher, no workload and no device.

## Legs

| Leg | What it does | Expected |
|---|---|---|
| bug | Root page, `PushAsync` a page, `PushModalAsync` a page, then pop with a canceling `ModalPopping` handler | `pop`/`goto-dotdot`: 101 events then popped. `hang`: the call has not returned after 3 s (`callReturned=False`) with more than 10,000 events |
| control | Same, but no page pushed under the modal | 1 event, cancel honored, `modal=1`; `hang`: `callReturned=True` |
| workaround | Same setup as bug, but cancel in `Shell.Navigating` instead of `ModalPopping` | The call returns, `modalPopping=0`, `modal=1`; `hang`: `callReturned=True` |

Scenarios: `pop` = `Navigation.PopModalAsync()`, `goto-dotdot` = `Shell.GoToAsync("..")`, `hang` = the handler always cancels and the call runs on a dedicated background thread; the handler is released after detection so the process can exit.

There is no fix leg: the loop is inside `ShellSection` internals, which user code cannot patch. Workaround: cancel in `Shell.Navigating` instead of `ModalPopping`.

Each leg writes `results/results-<scenario>-<leg>.json` and a `REPRO-RESULT` marker line. CI fails a leg if the marker or JSON is missing, and the workflow is green only when every bug leg shows the bug and every control and workaround leg is clean.

CI: https://github.com/TheCodeTraveler/maui-shell-modalpopping-cancel-loop-repro/actions/runs/47254317334 (green = bug jobs show the loop; control and workaround jobs are clean)

Upstream issue: https://github.com/dotnet/maui/issues/41235

## Root cause and recommended fix

- `Navigation.PopModalAsync` and `GoToAsync("..")` enter [`ShellNavigationManager`](https://github.com/dotnet/maui/blob/5e4acac29f253a7e969c2bf0f6479eb110783be2/src/Controls/src/Core/Shell/ShellNavigationManager.cs#L173-L180) and reach `ShellSection.PrepareCurrentStackForBeingReplaced`, whose [`while (navStack.Count > popCount && Navigation.ModalStack.Count > 0)` loop](https://github.com/dotnet/maui/blob/5e4acac29f253a7e969c2bf0f6479eb110783be2/src/Controls/src/Core/Shell/ShellSection.cs#L440-L466) calls `PopModalAsync` and rebuilds `navStack`.
- When `Window.OnModalPopping` cancels, [`ModalNavigationManager.PopModalAsync`](https://github.com/dotnet/maui/blob/5e4acac29f253a7e969c2bf0f6479eb110783be2/src/Controls/src/Core/Platform/ModalNavigationManager/ModalNavigationManager.cs#L603-L616) returns `null` synchronously and the stack is unchanged, so the loop repeats.
- With no page pushed under the modal, the [bounded `PopModalStackToPage` path](https://github.com/dotnet/maui/blob/5e4acac29f253a7e969c2bf0f6479eb110783be2/src/Controls/src/Core/Shell/ShellSection.cs#L938-L968) is used and does not loop.
- Fix: break out of the loop when a pop leaves `ModalStack` unchanged, and treat the navigation as canceled. The modal-only path, `PopModalStackToPage`, already stops after the starting number of modals.
