---
title: Hard-to-follow code
related: [CTS0106, CTS0107, CTS0084]
---

## What it is

A program, function block, function, method or action whose branches and
loops, weighted by how deep they nest, score above the limit (option
`limit`, 100 by default). Each `IF`, `CASE`, `FOR`, `WHILE` and `REPEAT`
counts as deep as it is nested (1 at the top, 2 inside one block, and so
on), and each `ELSIF` and `ELSE` one more. A `CASE` counts once however many
labels it has, so a flat table of a hundred states scores little, and an
`IF` buried five blocks deep scores five.

The message gives the score, the lines of code and the deepest nesting.
Comments and blank lines are not counted.

## Why it is dangerous

A reader has to hold every enclosing condition in mind to know when a line
runs. Past a few levels nobody does that reliably: a change to one branch
breaks a case two levels up, a step is missed in one of the copies, and
online debugging means stepping through hundreds of lines a cycle. The
score grows with what the reader must track, not with the number of lines.

## Example

With the limit set to 10:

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
- Combine conditions that always go together into one boolean with a name
  (`xReady := xAuto AND xPart AND xClamped;`).
