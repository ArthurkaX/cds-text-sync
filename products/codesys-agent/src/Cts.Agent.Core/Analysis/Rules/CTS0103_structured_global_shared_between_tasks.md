---
title: Structured global shared between tasks
related: [CTS0102, CTS0104]
---

## What it is

A GVL variable, or a variable of a program (`PROG.stData`; not its
`VAR_TEMP`, made anew on each call, nor a `VAR_IN_OUT`, the caller's), of a structure
(or union), array or string type that a task of an application writes, whole or in part, and another task of the same
application reads, where the read can take in part old and part new values:

- one piece of code (a POU, method or action) changes several parts and one
  piece of code in the other task reads at least two of them, or
- a whole structure, array or string is copied on one side and meets
  several parts the other side writes or reads, or a whole copy on the
  other side.

A read of one `INT` field, or a write of one, sees the field whole, and so do
flags set by different code: each is a value of its own. A `BOOL` part set or
cleared with a literal is an event of its own too (a request, its
acknowledgement, requests cleared once served), unless the same arm of the
code stores another value in another part the reader takes too: a mode
switched (`xAuto := TRUE; xManual := FALSE;`) or data and the flag that says
it is valid stay one update. A variable whose
type is a number or a word is never reported, its bits included; two members
of one union are one part. A member of a union read as a value wider than
the pieces another member is written in (a `REAL` over bytes written one by
one, or over a byte array copied whole) is reported; bits set in a word laid
over a union are not. Several tasks that write different parts of the
variable are listed together as writers; tasks that write the same part are
CTS0102's instead. A variable handed to a `VAR_IN_OUT` counts as what the
callee does with the parameter: read, written, or not touched at all, and a
property used counts as what its `GET` or `SET` does.

A read that only feeds a display is not reported: the value of a plain
assignment, through pure functions at most (operators, conversions, string
functions, project functions that write no global and take no address),
into a global or a part of one that no code reads but such copies and that
is not placed at an address (`AT %Q`), or into a part of a function's
`VAR_IN_OUT` the function reads only so and that every caller binds to such
a global. A screen or a SCADA shows a torn copy for one cycle and the next
copy replaces it. A value read in a condition, handed to a call, taken by
address (`ADR`, `MEMCPY`), or copied into a variable of the program still
counts. A reader outside the code, such as a recipe manager or a file the
runtime writes from the variable, is not seen.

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
