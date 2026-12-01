---
title: Program or global instance run from several tasks
related: [CTS0102, CTS0029]
---

## What it is

A `PROGRAM` that two or more tasks of one application run, from the task
configuration or through calls, or a function block instance that the code
of two or more tasks calls (the instance or one of its methods): one declared
in a GVL, or one a program declares, which its own code calls by name
(`fbAxis()`) and other code through the program (`Fast.fbAxis()`,
`Fast.fbAxis.Stop()`). Reading an output of the instance is no call.

## Why it is dangerous

A program and its instances, and a GVL's instance, exist once. Both tasks run the same code on the
same variables: a timer, an edge detector or a state machine advances in two
rhythms at once, and a task that interrupts the other in the middle of the code
changes the state under it. Edges get lost, timers run at the wrong speed, and
a sequence jumps steps.

## Example

```st bad 1
PROGRAM Conveyor // cts:here
// cts:task TaskFast: Conveyor
// cts:task TaskSlow: Conveyor
VAR
    fbStart : R_TRIG;
END_VAR
IMPLEMENTATION
fbStart(CLK := TRUE);
```

```st bad 1
VAR_GLOBAL
    fbAxis : FB_Axis; // cts:here
END_VAR
FUNCTION_BLOCK FB_Axis
VAR
    nStep : INT;
END_VAR
PROGRAM Fast
// cts:task TaskFast: Fast
IMPLEMENTATION
fbAxis();
PROGRAM Slow
// cts:task TaskSlow: Slow
IMPLEMENTATION
fbAxis();
```

```st bad 1
FUNCTION_BLOCK FB_Axis
VAR
    nStep : INT;
END_VAR
PROGRAM Fast
// cts:task TaskFast: Fast
VAR
    fbAxis : FB_Axis; // cts:here
END_VAR
IMPLEMENTATION
fbAxis();
PROGRAM Slow
// cts:task TaskSlow: Slow
IMPLEMENTATION
Fast.fbAxis();
```

```st good
// cts:fb FB_Axis
PROGRAM Fast
// cts:task TaskFast: Fast
VAR
    fbAxis : FB_Axis;
END_VAR
IMPLEMENTATION
fbAxis();
PROGRAM Slow
// cts:task TaskSlow: Slow
VAR
    fbAxis : FB_Axis;
END_VAR
IMPLEMENTATION
fbAxis();
```

## When ignoring is legitimate

- The instance has no state of its own a call changes, or guards its code
  with a lock. A block of the project that declares no variables is not
  reported.
- The tasks never run at the same time (an init task, an event that fires
  only while the cyclic task is stopped).

## How to fix

Give each task its own instance, or call the program or instance from one
task only and hand its results to the others through variables that task
writes (see CTS0102). To run one program in two rhythms, split it into two
programs.
