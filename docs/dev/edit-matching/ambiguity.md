# Ambiguity is a refusal (`replaceAll`)

One edit must match exactly one place. When `oldStr` occurs several times the edit is NOT applied, and the response lists the count and the matching lines (1-based, the numbers you see in the transcript):

```
edit 2 of 3 (line 10): oldStr found 4 times (lines 10, 24, 31, 52) — add more context or set replaceAll: true
```

The label is `edit {i} of {n}`, 1-based like the line numbers next to it, and `(line …)` appears only when the model actually sent `approximateLine` — otherwise the report used to print `line -1`. At most five line numbers are listed, the rest elided with `…`, so the model knows WHERE to look without the payload growing with the file.

Silently replacing the first occurrence is how an edit lands in the wrong method: the model gets a success message, the file is changed, and nobody notices until the tests fail. The previous behaviour did exactly that.

`EditApplier.SelectSingle` decides, and the tie-breakers run in this order:

1. an all-empty search block is settled FIRST, before any counting AND before `replaceAll`: it carries no text to disambiguate with, so the legacy rule stands — a blank line near the hint (the nearest inside it), otherwise the first empty line in the file. A SAFETY VALVE, not a preference: no added context makes an empty search unique, so refusing it hands the model an edit it can never repair, and `replaceAll` would rewrite every blank line in the file;
2. otherwise a single occurrence wins;
3. the hint window (`approximateLine` ± 5) narrows the candidates;
4. among the candidates an exact whole-line block beats a fragment (substring) hit;
5. anything left is ambiguous.

With the 5-line tolerance a hint cannot disambiguate duplicates closer than ~10 lines to each other — intended: the hint is a position hint, not an identity.

`replaceAll: true` on an edit replaces EVERY occurrence, bottom-to-top (so an applied replacement cannot shift a pending index), skipping overlapping candidates. The response counts replacements separately from edits: `3/4 edits, 7 replacements`. An `approximateLine` hint is IGNORED by this branch — `replaceAll` means all of them, file-wide — and the payload does not say so: the schema calls the flag "replace every occurrence", which a reader may take as "every occurrence of the hinted region".

The flag never decides the scope of an EMPTY search: an all-empty block is settled before the branch runs, in BOTH hosts (`EditApplier.ApplyEdit` and `applyEdit`), so `oldStr: "\n"` + `replaceAll: true` touches one blank line and not every one. `selectEditTarget` has no guard of its own — it reaches the rule through `selectSingle`, which the C# `SelectSingle` does not need because its only caller guards first. An empty search is NEVER ambiguous, so its hint is NOT resolved by the "is the window unambiguous" question: with two blank lines inside `approximateLine +/- 5` that answers "no", and the first candidate in the FILE would put the edit near the top of a long file.

Within the window the answer is the candidate NEAREST the hint, not the first one in it; only with no candidate in the window does it fall back to the first blank line in the file (`EditApplier.FirstEmptyLine` / `diffMatch.firstEmptyLine`). "First in the window" is wrong because the window is five lines wide each way: a call saying "put the section header here", hint on line 33, blank lines at 30 and 32, landed on **30**, touched nothing the model pointed at, and still answered `1 replacements` — a silent miss with no signal to recover from. A tie keeps the earlier line — the rule that makes the two hosts agree: determinism, not distance, and the tests say so. A test for this must have BOTH blank lines inside the window — with one candidate inside it, "first" and "nearest" are the same answer and the test passes against either implementation (the first version did exactly that and proved nothing).

`EditApplyResult` carries `Outcome` (`Applied` / `NotFound` / `Ambiguous`), `StartLine` (0-based, -1 when nothing was applied), `AppliedCount` and `MatchLines`, so a caller never has to decode a `-1`.
