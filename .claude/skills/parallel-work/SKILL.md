---
name: parallel-work
description: Run roadmap tasks in parallel with Codex, Gemini or Claude sub-agents in git worktrees of this Unity project, compile-check them without Unity, and merge. Use when the user asks to parallelize work, delegate a task to Codex or Gemini, get a second opinion from them, or check their quota.
---

# Parallel work in SolarSystem

Read `docs/paralel-calisma.md` first: constraints, tools, the work packages and their order.

That document owns the constraints (one Unity editor, no LFS in worktrees, worktrees start from the
last commit), the tools and the package tables. This skill only lists the commands.

Other Claude sessions may be using the same checkout and editor: the "Oturumlar arası uyum" section of
that document has the rules, and `Tools/Agents/Session-Guard.ps1 -Status` shows who holds the editor
and which files.

## Steps

1. `powershell -NoProfile -ExecutionPolicy Bypass -File Tools/Agents/Quota.ps1` to see Gemini and Codex quota.
2. Pick packages from `docs/paralel-calisma.md` whose files do not overlap. A new package gets a task
   file in `docs/paralel-isler/` (goal, owned files, interface, tests, out of scope).
3. Start each one in the background (Bash/PowerShell `run_in_background`):
   `powershell -NoProfile -ExecutionPolicy Bypass -File Tools/Agents/Delegate.ps1 -Name <kebab-name> -TaskFile docs/paralel-isler/<file>.md -Agent codex -Effort high`
   It creates `.claude/worktrees/<name>` on branch `agent/<name>` (LFS skipped), runs the agent in
   write mode, compile-checks and feeds errors back (2 rounds), commits, and writes
   `Logs/Agents/<name>.report.md`.
   For a Claude sub-agent instead: create the worktree with `Tools/Agents/New-AgentWorktree.ps1 -Name x`
   and tell the sub-agent to work only there and run Compile-Check (do not use `isolation: "worktree"`:
   it checks out the 1.7 GB of LFS textures).
4. When each finishes: read the report and `git diff main...agent/<name>`. Optionally have the other
   model review it: `Tools/Agents/Ask.ps1 -Agents codex-cheap -Effort medium -Prompt "Review branch agent/<name> ..."`.
5. Ask the user before merging. Merge into the main checkout with `git merge` (never by applying the
   diff: git must know the branch is in), then with the Unity CLI
   (`unity command ... --project-path .`, see Commands in `CLAUDE.md`): `console status` (keep the
   cursor), `script recompile` and `script recompile_status` until `completed`,
   `console get --since <cursor> --level error`, then `test run --mode editor` (and
   `--mode playmode --async-tests true` with `test status` if relevant). Fix or send back.
6. Remove the worktree and branch after merging (`git worktree remove`, `git branch -d`). Update the
   roadmap item and say which model did which part.

Second opinions on hard decisions: `Tools/Agents/Ask.ps1 -Agents codex,gemini -Effort high -Prompt "..."`
(read-only, parallel, answers in `Logs/Agents`). Gemini is best for images and audio. Weigh the
answers yourself; they are opinions.
