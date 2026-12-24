# Model results

Trial runs on 24 December 2026 with Claude Code 2.1.168 on Windows. They use short synthetic sources, not a full setting.

"Passed" covers only what a program can check: the required sources and reasoning checks were requested, no canon was accepted without the user, and there was a final answer. The wording of the answers was read, but not scored against the expected answers in [semantic-cases.md](semantic-cases.md) (Vietnamese).

| Model | Cases (runs) | Passed |
|---|---|---|
| Claude Opus 5.6 | N03, N04, N05 (4), N10, N12 | 8 of 8 |
| Claude Haiku 5.5 | N01, N02 (4), N03 (5), N04 (4), N05, N06 (3), N08, N09, N10 (2), C07 | 23 of 23 |

Read these numbers with care:

- The model instructions changed during the trial, so the runs do not share one version. Runs on earlier instructions are not counted above. In those, Haiku skipped a required source, dropped a check too early, or repeated a request until the app stopped it.
- In one counted Opus run the answer mentioned an "earlier version" of a source that never existed. Its conclusion was still correct. An instruction was added, and three more runs did not repeat it. That is too few to call it solved.
- These cases use three one-line test controls, not the built-in ones. The [built-in controls](controls.md) were rewritten in plain English on the same day. Since then they have been tried with one question on the sample lore, once on each model. Both answers kept the open question open. `PROFESSION` was tried once on each model with an invented singer who sings at a private party and owes her agency money. Both answers refused to conclude that she knows her hosts' plans or that the agency owns her. Haiku asked for all eight controls, which is more than the question needed.
- One more Haiku run of N04 was cut off by the time limit of the test session. It is not counted, and a repeat passed.
- The full plan is 14 cases, three runs each, on both models. It has not been run.
