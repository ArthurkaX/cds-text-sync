---
title: Global written from several tasks
related: [CTS0103, CTS0104, CTS0096]
---

## What it is

A GVL variable, or a variable of a program (`PROG.x` in other code, `x` or
`THIS^.x` in the program's own code, its methods, actions and property
accessors; not its `VAR_TEMP`, made anew on each call, nor a `VAR_IN_OUT`, the caller's), that
the code of two or more tasks of one application assigns. What a task runs is its programs from the task configuration and everything
their code calls: function blocks (by type, whichever instance), methods,
actions and functions; of code in an application's folder, only that
application's, whatever another application's code of the same name (its own
`PLC_PRG`) calls. A child application's code uses its parent's objects:
its writes to the parent's lists, and the blocks of the parent it extends,
count, its own object of a name first. Its tasks are still taken as an
application apart: they are not counted with the parent's tasks, nor
followed into the parent's code, so what a parent's function the child
calls writes is in no task. A variable named bare is the one of the lists
of the code's own application where another application declares the name
too; two lists of one application that declare it, in whatever folders,
leave it open. Each task in the message lists the code that writes.

Only a part both tasks write counts: one task that writes `stCmd.xStart` and
another that writes `stCmd.xStop` share nothing, while two `BIT` fields, two
bits of one word or two members of one union are one write. Elements with
different numbers (`a[1]`, `a[2]`, `a[1, 2]`, `a[-1]`) are apart; an element
with any other index (`a[i]`, `a[i, 2]`) may be any one. A write that a
block's output (`fb(Q => GVL.x)`) makes counts. A variable handed to a
`VAR_IN_OUT` is written by the caller where the callee, or a callee it hands
the parameter on to, assigns the parameter or a part of it (`F(io :=
GVL.aCmd[2])` with `io.nSpeed := 5` writes `GVL.aCmd[2].nSpeed`); one the
callee never names is not touched. `THIS^.x` handed so is `x`, and
`THIS^.io` in the callee or its methods is the parameter as `io` is, also
in a method with its own `io`, which `io` alone names. A block's method or action called
through an instance (`Fast.fbFill.Clear()`) writes what the instance's
`VAR_IN_OUT` was given (`fbFill(aBuf := GVL.aBuf)`) in the task that calls
the method; one the block's own code calls, in the task that calls the
instance. Each instance has its own: `Fast.lineA.fbFill.Clear()` writes
what `lineA.fbFill` was given, not what `lineB.fbFill` was, while
`fbFill.Clear()` in the code of `FB_Line` runs for any instance of it and
writes what each one's `fbFill` was given. A property read (`fb.P`) runs its `GET` and one assigned (`fb.P
:= 5`) its `SET`, in the task of the code that uses it, the same way
(`PROG.P`, `THIS^.fbAxis.P`, `SUPER^.P`, a bare `P` in its block or
program); assigning it writes nothing of the instance itself. A
write passed through `ADR`, a pointer or a reference is not seen. A program that two tasks
run is reported once, by CTS0104, not here for each variable it writes;
its method or accessor that a task which does not run it calls writes in
that task, however many tasks run the program.

Writes that cannot lose anything are not reported:

- Writes that all store one literal (`FALSE` in each task, `0` in each),
  also through a `VAR_IN_OUT`: the same value stays whichever comes last.
  One value written two ways is one literal (`16#0F`, `INT#15` and `15`;
  `TRUE` and `1` in a `BOOL`). A constant's name or an expression counts
  as any value.
- A `BOOL` flag one task only sets and the other only clears (`TRUE` or
  `1`, `FALSE` or `0`, however written), each store under an `IF` or
  `CASE` (a request and its acknowledgement). Each store
  is whole and the last one wins, as if the two came in that order; a set
  while the request is being served merges with it, as requests on a flag
  do. A number, a computed value, a task that stores both values, or a
  store on every cycle (a clear that can wipe a set made after the test)
  is still reported.
- A write in the arm of `IF NOT xInit THEN ... xInit := TRUE; END_IF` that
  runs once at start-up: `xInit` is a `BOOL` in the `VAR` of the program or
  function block (one per instance), the arm needs the value it starts
  with (`IF xFirst THEN` for `xFirst : BOOL := TRUE`) and sets the other on
  every way through, and no code sets it back or hands it on. Such a write
  still counts for CTS0106. `IF xStart THEN xStart := FALSE; ...` with
  `xStart` starting `FALSE` waits for a trigger set from outside the code,
  runs again on each, and is reported.

## Why it is dangerous

A task of higher priority interrupts a lower one at any instruction. When both
change the same variable, an update the interrupted task was in the middle of
(`n := n + 1` is a read, an add and a write) is lost or mixed with the other
task's. On a multicore controller the tasks run at the same time, and the
window is wider. The fault shows up rarely and depends on timing, so a test
run seldom catches it.

## Example

```st bad 1
VAR_GLOBAL
    nCount : INT; // cts:here
END_VAR
PROGRAM Fast
// cts:task TaskFast: Fast
IMPLEMENTATION
nCount := nCount + 1;
PROGRAM Slow
// cts:task TaskSlow: Slow
IMPLEMENTATION
nCount := 0;
```

```st good
VAR_GLOBAL
    nCount : INT;
    xReset : BOOL;
END_VAR
PROGRAM Fast
// cts:task TaskFast: Fast
IMPLEMENTATION
IF xReset THEN
    nCount := 0;
END_IF;
nCount := nCount + 1;
PROGRAM Slow
// cts:task TaskSlow: Slow
IMPLEMENTATION
xReset := nCount > 100;
```

```st good
VAR_GLOBAL
    xCall : BOOL;
    nMode : INT;
END_VAR
PROGRAM Fast
// cts:task TaskFast: Fast
IMPLEMENTATION
IF xCall THEN
    nMode := 2;
    xCall := FALSE;
END_IF
PROGRAM Slow
// cts:task TaskSlow: Slow
VAR
    xInit : BOOL;
    nPressed : INT;
END_VAR
IMPLEMENTATION
IF NOT xInit THEN
    nMode := 1;
    xInit := TRUE;
END_IF
IF nPressed > 0 THEN
    xCall := TRUE;
END_IF
```

## When ignoring is legitimate

- The tasks never run at the same time: one is an init or event task that
  ends before the cyclic ones start, or a mode switch keeps the other idle.
- The writes are guarded by a lock (`SysSemEnter`/`SysSemLeave`, a
  `TestAndSet` flag) the rule cannot follow.
- The variable is a handshake the rule does not take as one (a side stores
  both values, or clears it on every cycle), and losing an edge in between
  does no harm.

## How to fix

Give the variable one owner: one task writes it, the others only read it. A
request from another task becomes a separate variable the owner reads and
acts on (a command, a reset flag). When two tasks must update shared data,
guard every access with a lock, or move both writers into one task.
