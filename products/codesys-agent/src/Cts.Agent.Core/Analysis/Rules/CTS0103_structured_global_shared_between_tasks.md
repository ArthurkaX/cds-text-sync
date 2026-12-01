---
title: Structured global shared between tasks
related: [CTS0102, CTS0104]
---

## What it is

A GVL variable of a structure (or union), array or string type that one task
of an application writes, whole or in part, and another task of the same
application reads, where the writer changes several parts the reader reads,
or one part too big to write in one step (a whole structure, a string). A read
of one `INT` field, or a write of one, sees the field whole and is not
reported. A variable two tasks write is CTS0102's instead.

## Why it is dangerous

Copying a structure, an array or a string takes many machine instructions.
When the writing task is interrupted halfway, or the reader is, the reader sees
some fields already new and the rest still old: a recipe with the new speed
and the old position, a string cut at a length it never had. A `BOOL` or an
`INT` is read and written in one instruction, so only data bigger than that
tears. 64-bit values (`LREAL`, `LINT`) are not reported, though on a 32-bit
target they tear the same way.

## Example

```st bad 1
TYPE ST_Recipe :
STRUCT
    rSpeed : REAL;
    rPosition : REAL;
END_STRUCT
END_TYPE
VAR_GLOBAL
    stRecipe : ST_Recipe; // cts:here
END_VAR
PROGRAM Fast
// cts:task TaskFast: Fast
VAR
    rTarget : REAL;
END_VAR
IMPLEMENTATION
rTarget := stRecipe.rSpeed * stRecipe.rPosition;
PROGRAM Slow
// cts:task TaskSlow: Slow
IMPLEMENTATION
stRecipe.rSpeed := 10.0;
stRecipe.rPosition := 250.0;
```

```st good
VAR_GLOBAL
    rSpeed : REAL;
END_VAR
PROGRAM Fast
// cts:task TaskFast: Fast
VAR
    rTarget : REAL;
END_VAR
IMPLEMENTATION
rTarget := rSpeed * 2.0;
PROGRAM Slow
// cts:task TaskSlow: Slow
IMPLEMENTATION
rSpeed := 10.0;
```

## When ignoring is legitimate

- The fields are independent: a reader never combines two of them, so a mix
  of old and new does no harm.
- A flag or a counter the writer changes last tells the reader the data is
  complete, and the reader checks it (a sequence number before and after the
  copy).
- The variable is written once at start-up, before the reading task runs.

## How to fix

Hand the data over in one step the reader can trust: keep two buffers and
switch an index the writer sets last, or copy under a lock (`SysSemEnter`).
Or let the task that uses the data also be the one that writes it.
