---
title: Global written from many places
related: [CTS0102, CTS0105, CTS0107]
---

## What it is

A GVL variable that the code of as many different POUs as the limit (option
`writers`, 4 by default) or more assigns. A method or action writes for its function
block or program, so the methods of one block count once. POUs that write
different fields of a structure, different bits or elements with different
numbers count apart: the message names the part the most POUs write
(`GVL.stCmd.xStart`, `GVL.aAxis[].nSpeed` for an element by a variable index),
and a POU that assigns the whole variable writes each of its fields, while one
that assigns a field does not write the whole. A POU that hands the variable
to a `VAR_IN_OUT` writes the parts the callee assigns through it. The message
lists the writers.

Whether the writers run in one task or several does not matter here: CTS0102
reports a variable two tasks write.

## Why it is dangerous

When a value is wrong, every writer is a suspect, and finding the one that
set it means reading all of them and working out the order they run in. A
writer added later silently overrides the others. Nobody owns the variable,
so nobody can say which value is right.

## Example

With the limit set to 3:

```st bad 1
// cts:option writers=3
VAR_GLOBAL
    xAlarm : BOOL; // cts:here
END_VAR
PROGRAM Motors
IMPLEMENTATION
xAlarm := TRUE;
PROGRAM Valves
IMPLEMENTATION
xAlarm := TRUE;
PROGRAM Panel
IMPLEMENTATION
xAlarm := FALSE;
```

```st good
// cts:option writers=3
VAR_GLOBAL
    xAlarm : BOOL;
    xMotorFault, xValveFault, xAcknowledge : BOOL;
END_VAR
PROGRAM Motors
IMPLEMENTATION
xMotorFault := TRUE;
PROGRAM Valves
IMPLEMENTATION
xValveFault := TRUE;
PROGRAM Alarms
IMPLEMENTATION
IF xAcknowledge THEN
    xMotorFault := FALSE;
    xValveFault := FALSE;
END_IF;
xAlarm := xMotorFault OR xValveFault;
```

## When ignoring is legitimate

- A command variable every station may set and one owner resets (a request
  flag): the writes are the protocol.
- A scratch area a sequence of steps fills one after another by design.

## How to fix

Give the variable one owner, the POU that decides its value. The others
write their own inputs to it (a fault, a request, a command variable) and the
owner combines them; or they call a method of the owner instead of writing
its data. Then the variable is set in one place, and its value is explained
by reading one POU.
