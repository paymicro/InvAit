# File writes (`create_file`) and file identity

How an encoding and a line ending are decided: what `create_file` puts on disk, and how an existing
file is IDENTIFIED before `create_file` or `edit_file` touches it, or `read_files` decodes it. Both
writing tools share one identity on purpose — an edit re-saves the whole file, so a wrong decode there
is a rewrite, not a display problem — and `read_files` shares it so a file the agent can edit cannot be
unreadable to it.

| Part | Answers |
|------|---------|
| [rules.md](file-writes/rules.md) | Where the code lives, the defect this replaces, the situation → encoding → line-endings table |
| [identity.md](file-writes/identity.md) | The one separator algorithm, the identification ladder, `read_files`' different consequences |
| [modes.md](file-writes/modes.md) | The required `mode` property and its alias table, the badge, `.editorconfig` resolution and a rotten config |
| [report.md](file-writes/report.md) | What the tool result says, and which test pins each rule |

## Related

- [edit-matching.md](edit-matching.md) — the shape of `edits` and the per-edit refusals
- [arguments.md](edit-matching/arguments.md#schema-and-arguments) — the strict-schema `required` rule
- [batch.md](edit-matching/batch.md#the-batch-lives-in-toolcore) — why `InvAit` stays logic-free
- [ports-and-tests.md](edit-matching/ports-and-tests.md#known-limitations) — the untested VS host wiring
