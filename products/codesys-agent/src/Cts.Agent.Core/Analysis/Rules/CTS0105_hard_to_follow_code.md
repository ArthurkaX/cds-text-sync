---
title: Hard-to-follow code
related: [CTS0106, CTS0107, CTS0084]
---

## What it is

A program, function block, function, method or action whose branches and
loops, weighted by how deep they nest, score above the limit (option
`limit`, 100 by default) and that nests at least four levels deep (option
`depth`, 4 by default). Each method and action is scored on its own, apart
from its block.

The score adds up:

- Each `IF`, `CASE`, `FOR`, `WHILE` and `REPEAT` counts as deep as it is
  nested: 1 at the top of the body, 2 inside one block, and so on. An `IF`
  buried five blocks deep counts five.
- Each `ELSIF` and each `ELSE` counts one more, the `ELSE` of a `CASE` as
  well as that of an `IF`.
- A `CASE` is one decision and its labels are the rows of one table: they
  add nothing, however many there are. The code of an arm is nested one
  level deeper than the `CASE`, as the code of an `IF`'s branch is, and
  what it holds counts at that depth, arm after arm. A `CASE` of a hundred
  steps that each assign a value scores 1; one whose steps each hold an
  `IF ... ELSE` scores 1 and 3 per step.
- Words in comments and strings (`(* IF *)`, `'CASE'`) are not code and
  count nothing.

Code that never nests four deep is not reported, however high it scores.
A reader of it holds three conditions at most; what makes its score high is
the number of steps or of copied blocks, and splitting it into steps does
not make it shorter: a loop or a function over the copies does.

The message gives the score, the lines of code and the deepest nesting. A
line of code is a line of the body that holds code: blank lines, lines with
only a comment and the body's own closing line (`END_FUNCTION_BLOCK`,
`END_METHOD`) are not counted; `END_IF`, `END_CASE` and the other ends of
blocks are.

## Why it is dangerous

A reader has to hold every enclosing condition in mind to know when a line
runs. Past a few levels nobody does that reliably: a change to one branch
breaks a case two levels up, a step is missed in one of the copies, and
online debugging means stepping through hundreds of lines a cycle. The
score grows with what the reader must track, not with the number of lines.

## Example

With the limit set to 10, the nested `IF`s score 1, 2, 3 and 4 by depth
and each `ELSE` one more: 12, nested 4 deep. The state machine scores 8,
nested 2 deep.

```st bad 1
// cts:option limit=10
FUNCTION_BLOCK FB_Station // cts:here
VAR_INPUT
    xAuto, xPart, xClamped, xDone : BOOL;
END_VAR
VAR
    nStep : INT;
END_VAR
IMPLEMENTATION
IF xAuto THEN
    IF xPart THEN
        IF xClamped THEN
            IF xDone THEN
                nStep := 30;
            ELSE
                nStep := 20;
            END_IF;
        ELSE
            nStep := 10;
        END_IF;
    END_IF;
END_IF;
```

```st good
// cts:option limit=10
FUNCTION_BLOCK FB_Station
VAR_INPUT
    xAuto, xPart, xClamped, xDone : BOOL;
END_VAR
VAR
    nStep : INT;
END_VAR
IMPLEMENTATION
IF NOT (xAuto AND xPart) THEN
    RETURN;
END_IF;
CASE nStep OF
    0: IF NOT xClamped THEN nStep := 10; END_IF;
    10: IF xClamped THEN nStep := 20; END_IF;
    20: IF xDone THEN nStep := 30; END_IF;
END_CASE;
```

## When ignoring is legitimate

- Generated code, or code copied from a vendor example that is kept as it is
  to compare with new versions.
- A block that is retired and only waits to be deleted.

## How to fix

- Return early: test what makes the rest pointless first and leave
  (`IF NOT xAuto THEN RETURN; END_IF;`), instead of wrapping everything in it.
- Turn nested conditions into a state machine: a `CASE` over a step
  variable, each step a short test of what moves it on.
- Move each step or each concern into a method or an action with a name
  that says what it does; the body then reads as a list of calls.
- Write copies of one block (one per motor, per station) once, as a loop
  over an array or a function called per copy.
- Combine conditions that always go together into one boolean with a name
  (`xReady := xAuto AND xPart AND xClamped;`).
