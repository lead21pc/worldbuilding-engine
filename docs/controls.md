# Controls

A control is a short Markdown file that tells the model how to check one kind of reasoning, such as who holds authority or whether a rescue was possible. The app sends a control only when the subject needs it.

A control never holds lore. It must work for a fantasy kingdom, a space station and a modern town.

## The built-in controls

| ID | Checks |
|---|---|
| [STRUCTURE_AGENCY](../src/Fth.Core/Controls/STRUCTURE_AGENCY.md) | Relations between parts of the world, power and authority, what actors know and choose |
| [INSTITUTIONS](../src/Fth.Core/Controls/INSTITUTIONS.md) | Whether institutions, rules and societies can work under the world's own premises |
| [ECONOMY](../src/Fth.Core/Controls/ECONOMY.md) | Resources, funding, scarcity and intervention |
| [WAR](../src/Fth.Core/Controls/WAR.md) | Command, movement, supply, information and escalation |
| [ACTOR_RECEPTION](../src/Fth.Core/Controls/ACTOR_RECEPTION.md) | How people receive laws, orders, rumours and doctrine |
| [BELIEF_CULTURE](../src/Fth.Core/Controls/BELIEF_CULTURE.md) | Religion, custom, symbols and how they spread |
| [MORTALITY](../src/Fth.Core/Controls/MORTALITY.md) | Survival, rescue, capture, death and return |

## How the app uses them

[catalog.json](../src/Fth.Core/Controls/catalog.json) lists every control. The model sees the triggers in that list and asks for the controls that matter. The app then sends the whole file, together with the controls it requires. The model cannot change a control, and a control cannot grant permission or make canon.

| Field | Meaning |
|---|---|
| `id` | Name in capital letters. The file is `<id>.md` |
| `payload_reference` | The file name |
| `include_trigger` | When the control is needed. Start with "The conclusion depends on" |
| `exclude_trigger` | When it is not needed, although the subject is mentioned |
| `hard_requires` | Controls that always come with this one. Cycles are rejected |
| `conditional_requires` | Controls that come with it unless the condition in `when` clearly does not apply. Conditions are described at the top of the catalog |
| `payload_sha256` | Checksum of the file, so that a changed file cannot slip in unnoticed |

## File format

Every file has the same parts in the same order. A test checks this.

```markdown
# Title

## Purpose
One or two sentences: which mistake does this prevent?

## Keep apart
- Pairs of things that are easily confused.

## Rules
1. Numbered rules, 1, 2, 3 without gaps. Optional `###` headings may group them.

## Check before you answer
- Questions the model asks about its own draft.

## Stop when
What is enough, so that the answer does not grow without limit.
```

Writing advice:

- Use full sentences and plain words. Avoid private abbreviations, `A != B` chains and names from your own setting.
- One rule, one idea. If two controls need the same rule, keep it in one and refer to the other by its title.
- State both directions. "Do not assume it works" also needs "do not assume it does not exist".
- Do not repeat what [Instructions.md](../src/Fth.Core/Model/Instructions.md) already says about sources, canon and unknowns.
- Shorter is better. Every control takes space from the lore. The built-in ones have about 550 to 820 words.
- Use plain ASCII characters, with straight quotes.

## Change a control

1. Edit the `.md` file.
2. Update the checksum:

   ```powershell
   dotnet run --project tests/Fth.Core.Tests -c Release -- --update-control-hashes
   ```

3. Run the format check:

   ```powershell
   $env:FTH_TEST_TEMP = Join-Path $env:TEMP 'worldbuilding-engine-tests'
   dotnet run --project tests/Fth.Core.Tests -c Release -- --only control
   ```

4. Start the app and ask a question that needs the control. The list under the answer shows whether it was used.

## Add a control

1. Write `src/Fth.Core/Controls/<ID>.md` in the format above.
2. Add an entry to `catalog.json`. Use `"payload_sha256": "NEW"`; step 2 above fills it in.
3. Raise the number of controls in the test `built_in_controls_load_with_triggers` in `tests/Fth.Core.Tests/ModelTests.cs`.
4. Continue with steps 2 to 4 above, and add a row to the table on this page.

To remove one, delete its file, its entry and every reference to its ID in the catalog, and lower the number in the test. Conversations that already use a removed control no longer open correctly, so do this only in a new `FTH_HOME`.

Controls that only make sense for your own world are welcome in your fork. A pull request should be useful in any world.
