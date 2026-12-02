---
title: Folders that use each other
related: [CTS0105, CTS0106]
---

## What it is

Two folders of one application whose code refers to each other, where one
side does so only a few times (option `few`, 3 by default) and the other
many times (option `many`, 10 by default). A folder here is the one right
below the application, with all its subfolders; an object in the application
itself belongs to no folder. A reference is one of:

- a call of a function, a program, or a block's method or action, and a
  property read or written;
- a global variable used;
- a program's variable used from outside the program: `PRG_Main.nCount`,
  `PRG_Main.fbAxis()`, `PRG_Main.fbAxis.Stop()`;
- a type: of a variable, of a structure's field, an alias's base type, a
  function's result, or one extended or implemented.

Each counts once per object that makes it. A global variable list declaring
a variable of another folder's type only stores that folder's data and ties
nothing. A program a task runs is where the code starts: the rest is used
from it, so its own few uses of a folder are not what ties the two.

There is one finding per object on the few side, a block with its methods
and actions, at its first reference, naming each of its references and the
move that cuts them. A property is named as the property
(`uses the property 'PRG_Main.P_Speed'`), whether it is read, written or both;
its Get and its Set still count as two references.

## Why it is dangerous

When two folders use each other, neither can be understood, tested, copied
into another project or changed alone: they are one tangle that only looks
like two parts. Usually one object sits in the wrong folder, or a general
block learned something about one machine. A few references against many
point at exactly that object.

## Example

With few set to 1 and many to 2:

```st bad 1
// cts:option few=1
// cts:option many=2
FUNCTION F_Scale : REAL
// cts:folder Common
VAR_INPUT
    nRaw : INT;
END_VAR
IMPLEMENTATION
F_Scale := INT_TO_REAL(nRaw) * rGain; // cts:here
FUNCTION_BLOCK FB_Conveyor
// cts:folder Conveyor
VAR
    rSpeed, rLoad : REAL;
END_VAR
IMPLEMENTATION
rSpeed := F_Scale(1);
rLoad := F_Limit(rSpeed);
VAR_GLOBAL
// cts:folder Conveyor
    rGain : REAL;
END_VAR
FUNCTION F_Limit : REAL
// cts:folder Common
VAR_INPUT
    rIn : REAL;
END_VAR
IMPLEMENTATION
F_Limit := rIn;
```

```st good
// cts:option few=1
// cts:option many=2
FUNCTION F_Scale : REAL
// cts:folder Common
VAR_INPUT
    nRaw : INT;
    rGain : REAL;
END_VAR
IMPLEMENTATION
F_Scale := INT_TO_REAL(nRaw) * rGain;
FUNCTION_BLOCK FB_Conveyor
// cts:folder Conveyor
VAR
    rSpeed, rLoad, rGain : REAL;
END_VAR
IMPLEMENTATION
rSpeed := F_Scale(1, rGain);
rLoad := F_Limit(rSpeed);
FUNCTION F_Limit : REAL
// cts:folder Common
VAR_INPUT
    rIn : REAL;
END_VAR
IMPLEMENTATION
F_Limit := rIn;
```

## When ignoring is legitimate

- The folders are only an order for the eye and the project never splits
  along them.
- Two folders are halves of one part by design, kept apart for size.

## How to fix

`cts diagram modules` draws every folder and what ties them; a loop is red.
Its counts are those of this rule. The finding names the move that cuts the
object's references, chosen from what the whole application uses: it unties
this loop, ties no two other folders and adds to no other loop, with the
fewest loops left and then the fewest new uses between folders:

- Move the object into a folder it uses or that uses it, when that is where
  it belongs (a block that knows one machine is not a common one). When the
  move unties other loops of the object too, the finding says which.
- Move what it refers to into its folder, when only that one uses it. A
  type moves there only when that folder uses it most; a type many folders
  use goes, with the types it is made of, into a folder of shared types.
- Hand in what it needs through an input or a `VAR_IN_OUT` instead of
  reaching for another folder's global, program variable or code. A type
  cannot be handed in, nor anything to a program a task runs.

When no one move unties the loop, the finding says so.

`cts diagram modules --since REF` shows afterwards which loops are gone.
