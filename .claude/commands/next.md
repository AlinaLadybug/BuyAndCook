---
description: Pick the next open task from tasks/TODO.md and plan it before coding
---
Pick the task to work on.

1. If `$ARGUMENTS` is not empty, use it as the task.
2. Otherwise read `tasks/TODO.md`. Take the first unchecked item that does not need the user's decision.
3. Restate the task in one sentence.
4. Write a plan of at most 5 numbered steps.
5. Write the success check: the exact command or manual step that proves the task is done.
6. Wait for the user to confirm the plan before editing any files.
