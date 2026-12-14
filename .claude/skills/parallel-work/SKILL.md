---
name: parallel-work
description: Run roadmap tasks in parallel with Codex, Gemini or Claude sub-agents in git worktrees of this Unity project, compile-check them without Unity, and merge. Use when the user asks to parallelize work, delegate a task to Codex or Gemini, get a second opinion from them, or check their quota.
---

# Parallel work in SolarSystem

Read `docs/paralel-calisma.md` first: constraints, tools, the work packages and their order.

Key facts:
- One Unity editor, in the main checkout only. Worktrees have no Library (26 GB, the disk is nearly
  full), so Unity never opens them. Tests, scenes, prefabs, shaders and packages are done in the main
  checkout, one at a time, after merging.
- `Tools/Agents/Compile-Check.ps1 -Root <worktree>` compiles the four project assemblies in ~7 s
  without Unity (uses the main checkout's generated .csproj and Library/ScriptAssemblies).
- Worktrees start from the last commit. Uncommitted work in the main checkout is not in them: ask the
  user to commit it before starting parallel tasks.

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
5. Ask the user before merging. Merge into the main checkout, then `assets-refresh`, read the console,
   run `tests-run` (EditMode, then PlayMode if relevant). Fix or send back.
6. Remove the worktree and branch after merging (`git worktree remove`, `git branch -d`). Update the
   roadmap item and say which model did which part.

Second opinions on hard decisions: `Tools/Agents/Ask.ps1 -Agents codex,gemini -Effort high -Prompt "..."`
(read-only, parallel, answers in `Logs/Agents`). Gemini is best for images and audio. Weigh the
answers yourself; they are opinions.
