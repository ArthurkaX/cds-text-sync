---
title: Global written from several tasks
related: [CTS0103, CTS0104, CTS0096]
---

## What it is

A GVL variable that the code of two or more tasks of one application assigns.
What a task runs is its programs from the task configuration and everything
their code calls: function blocks (by type, whichever instance), methods,
actions and functions. Each task in the message lists the code that writes.

Only a part both tasks write counts: one task that writes `stCmd.xStart` and
another that writes `stCmd.xStop` share nothing, while two `BIT` fields, two
bits of one word or two members of one union are one write. Elements with
different numbers (`a[1]`, `a[2]`, `a[1, 2]`, `a[-1]`) are apart; an element
with any other index (`a[i]`, `a[i, 2]`) may be any one. A write that a
block's output (`fb(Q => GVL.x)`) makes counts. A variable handed to a
`VAR_IN_OUT` is written by the caller where the callee, or a callee it hands
the parameter on to, assigns the parameter or a part of it (`F(io :=
GVL.aCmd[2])` with `io.nSpeed := 5` writes `GVL.aCmd[2].nSpeed`); one the
callee never names is not touched. Writes that all store one literal
(`FALSE` in each task, `0` in each) leave the same value whichever comes
last and are not reported; a literal stored by a callee through a
`VAR_IN_OUT`, a constant's name or an expression counts as any value. A
write passed through `ADR`, a pointer or a reference is not seen, nor a
property's code. A program that two tasks run is reported once, by CTS0104,
not here for each variable it writes.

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

## When ignoring is legitimate

- The tasks never run at the same time: one is an init or event task that
  ends before the cyclic ones start, or a mode switch keeps the other idle.
- The writes are guarded by a lock (`SysSemEnter`/`SysSemLeave`, a
  `TestAndSet` flag) the rule cannot follow.
- The variable is a handshake one side sets and the other resets, and losing
  an edge in between does no harm.

## How to fix

Give the variable one owner: one task writes it, the others only read it. A
request from another task becomes a separate variable the owner reads and
acts on (a command, a reset flag). When two tasks must update shared data,
guard every access with a lock, or move both writers into one task.
