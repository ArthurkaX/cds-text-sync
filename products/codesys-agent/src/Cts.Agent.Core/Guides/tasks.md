# Untangle what the tasks share

Use this when two tasks of one application reach the same globals. A task of higher priority interrupts a lower one in the middle of its cycle. A variable both write then loses one of the writes. A structure the reader copies while the writer is halfway through mixes old and new fields. An FB instance called from both runs twice in one cycle, or once on top of itself. None of this shows up in a build or in a simulation test: it shows up on the plant, now and then.

Everything here reads `project-view/` offline. No IDE and no PLC are needed until the change is imported.

## 1. See what is shared

```
cts analyze --rule CTS0102 --rule CTS0103 --rule CTS0104   (the hazards, each at its declaration)
cts diagram tasks                                          (the picture: tasks, GVLs, how many each writes and reads)
cts diagram tasks GVL_HMI                                  (one GVL, variable by variable)
cts diagram tasks MainTask                                 (what one task shares, and with whom)
```

- CTS0102: a global two tasks write. CTS0103: a structure, array or string one task writes and another reads. CTS0104: a program two tasks run, or an FB instance of a GVL or a program two tasks call (`PRG_Main.fbAxis()` from another task).
- A finding names, per task, the code that makes the access: `'Fast' (FB_Log.Save) and 'Slow' (Slow)`. That code, or the program or block that calls it, is what moves.
- A global every task only reads is not a hazard and is not drawn.

## 2. Let cts weigh the moves

```
cts diagram tasks --moves
```

Each move is a program or a function block that makes a hazard, and the task to run it in instead:

- A **program** of a task's list moves into the other task's list (step 4).
- A **function block** moves by calling its instance from a program of the other task. A block moves for every instance: `FB_Motor=TaskFast` means every FB_Motor runs in TaskFast. When only one instance should move, move that one call by hand.
- A **function, method or action**, or a **program that code calls** rather than a task's list, never moves on its own. It runs in the task of the code that calls it. When it makes the hazard, the move names the nearest program or block that calls it. So does a program or block that several places in the task call. When no single caller fixes anything, the hazard gets no move: change the code that calls it (step 4).

Each move says how many hazards it fixes and adds, and how it changes how often and how urgently the code runs. For example:

```
move FB_Log=TaskFast: fixes 2, adds 0; from TaskSlow to TaskFast: runs every 2 ms instead of 50 ms, priority 1 instead of 10
  [WARN] runs 25 times as often: its run time weighs on TaskFast's 2 ms cycle; more urgent: it now holds up the tasks it waited for
```

A `[WARN]` line (`warning` in `--json`, orange in `cts diagram view`) marks a move that may not suit the code:

- **Less urgent at the same pace.** At a lower priority (a higher number) and the same interval, the code now waits for the tasks it used to hold up: it runs after them, and how much later varies.
- **More urgent.** At a higher priority (a lower number) the code now holds up the tasks it used to wait for.
- **Twice as often or more.** The code runs more often and lengthens the fast task's cycle. Heavy code (string building, logging, socket calls, a loop over an array) does not belong in a 1 ms task.
- **Half as often or less.** The code reacts later. A safety or motion signal does not belong in a 100 ms task.
- **Another kind of task.** A cyclic task and a freewheeling or event task run the code at paces that cannot be compared.

Moves that add nothing come first. Among those, the most fixed come first, then the mildest warning, then the least change of rhythm, then the least code moved. The warnings above go from mild to grave; a change of interval weighs more the larger it is (twice is milder than 25 times, slower as faster), and a pace that is not an interval (another kind of task, an event, an interval not known) weighs more than any change of interval; warnings on one move add up. A move that another one does with less code is left out when that other one changes the rhythm no more in any way: no kind of warning the first lacks, no larger change of interval and no more priority steps. The best move is often between two tasks of the same interval, warned of or not: two 2 ms tasks at different priorities that share half their globals are one task in practice. The answer ends with a move to draw: of the ten shown, one that adds nothing if there is one, then the one with the mildest warning (one with none if there is one), the first of equals.

Only the hazards `cts analyze` reports count. One that the baseline, a suppression, a `cts:ignore-file` directive or the configuration hides gets no move and is not in `fixes N`, and a hazard a move would make that the configuration or a directive would hide is not in `adds M`. Nor is it in `hazards=N` or red in the drawings, here and in `cts diagram view`: it is drawn as what the tasks share. Two applications that run the same code from the POU pool each have its hazard, and `cts analyze` tells the two findings apart only by a number: the drawings and the moves hide the same one it does.

## 3. Draw the result before changing anything

```
cts diagram tasks --move FB_Log=TaskFast
cts diagram tasks --move FB_Log=TaskFast --move PRG_Alarm=TaskFast
cts diagram tasks --move FB_Log=TaskFast --moves          (what is left to do after it)
```

The picture shows both versions. What goes away is dotted and grey, what is new is thick. Changed counts read `(was writes 2)` and `2 hazards → 0`. The answer lists each hazard as `fixed:` or `new:`, and each move's rhythm with its warning. `--move` takes a program of a task's list or a function block; it refuses a function, method or action, and a program that code calls. Nothing in the project changes.

## 4. Make the change in the code

Pick the smallest change that makes one task the only writer:

- **Move the call.** Take the call of the block, function or method out of the program of one task and put it into the program of the other. Pass what it needs through variables that only one task writes.
- **Make one task the owner.** Only the owner writes the variable. Another task that wants it changed sets a request flag that only it writes, and the owner acts on the flag and clears its own acknowledge. Two flags, one writer each.
- **One instance per task.** An FB instance in a GVL or a program that two tasks call becomes two instances, one in each task's program. Shared state goes through owned variables as above.
- **Copy whole, then flip.** For a structure that one task writes and another reads, the writer fills one of two copies and then writes a single index naming the copy that is ready. The reader reads the index first, then that copy.
- **Move a program.** A program runs in the tasks whose PouList names it, in their `.xml` under `Task Configuration`. To move it, cut its `<Single ...>` entry (the one holding its name) out of one task's PouList and paste it into the other's. For a program in two tasks, remove one entry. `cts import` carries the task objects. A task left with no program runs nothing: leave it, or delete it in the IDE.

When none of these fits, a lock (the semaphores of the SysSem library) serializes the access. A lock costs a wait in the fast task, so it is the last resort.

## 5. Check before and after

```
cts diagram tasks --since HEAD          (the change against the last commit: fixed and new hazards)
cts diagram tasks --since HEAD~1        (the same once the change is committed)
cts analyze --changed                   (the rules on what changed)
cts import --dry-run -> cts import -> cts build
```

`--since` takes any commit, branch or tag: the version from before the change. `--since main` on a branch shows what the whole branch did to the tasks. The work tree and git's index stay as they are. When the change is done, `cts diagram view` holds the Tasks tab for the engineer to look at, with each move drawn before and after.

## What it does not see

- Access through a pointer or a reference. A variable handed to a VAR_IN_OUT counts as what the callee does with the parameter.
- Writes that cannot lose anything, for CTS0102: the same literal from each task, a BOOL flag one task sets and another clears each under a condition (a request and its acknowledgement), and a write under a start-up latch (`IF NOT xInit THEN ... xInit := TRUE; END_IF`).
- Tasks of different applications. They never share memory, so they are never counted together. A child application's tasks are not counted with its parent's either. The child's code sees the parent's objects (its calls, globals and base blocks count, its own object of a name first), but its tasks are not followed into the parent's code: what a parent's function or block that the child calls writes is in no task.
- Timing. cts knows each task's interval and priority, but not how long its code runs.
