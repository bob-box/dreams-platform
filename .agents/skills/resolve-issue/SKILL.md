---
name: resolve-issue
description: Coordinate planner, implementer, and reviewer agents to resolve a selected Borderland Dreams GitHub issue through draft PR, repair, independent review, and CI.
---

# Resolve a GitHub issue

Invoke with `$resolve-issue #123`, `/resolve-issue #123`, or a specific issue URL in `bob-box/dreams-platform`. Follow `AGENTS.md`. When explicitly asked to use a Goal, use PR readiness on an independently approved, CI-green head as the completion condition.

1. **Prepare.** Find the selected issue's existing branch and PR, and assign the issue to the current user (`gh issue edit <number> --add-assignee @me`). Resume the matching authorized draft or create an isolated issue worktree based on current `main`. Preserve user changes. On resume, recover the criteria, open findings, and replies from the PR and local plan. Supply the same absolute worktree path to all roles so ignored plans are available across handoffs.
2. **Plan.** Spawn the `issue-planner` role in a fresh context with the issue and worktree. Wait for the written plan, acceptance criteria, and verification plan. Resolve material product questions before implementation.
3. **Implement.** Spawn `issue-implementer` in a separate fresh context with the issue, worktree, and plan paths. If the issue is of type bug, require it to first write a failing unit test reproducing the bug, run it and validate it fails, and then implement the fix and make sure it passes. Wait for the draft PR and test evidence. Retain its agent ID for all repairs.
4. **Review.** Spawn `issue-reviewer` with no inherited history. Supply the issue, standalone criteria, worktree, PR base and head SHAs, verification evidence, and the trusted [thermo-nuclear review skill](../thermo-nuclear-code-quality-review/SKILL.md) from the coordinating checkout. Withhold the private design and implementation discussion. Publish the review against its SHA and link each finding to an inline thread or stable PR comment.
5. **Iterate.** Send all findings to the same implementer to fix or reply. Send public replies, updated evidence, and current SHAs back to the reviewer for a full re-review, including after rebuttal-only rounds. Only the reviewer can clear a finding. Route actionable CI failures to the implementer and re-review any changed head. Continue while progress is possible. If a dispute repeats without new evidence or a required capability is unavailable, leave the draft open and report the precise blocker.
6. **Finish.** Confirm the review covers the current base and head, every blocker is cleared, and `PR CI / Build and test` passed for the current PR revision. Recheck if the revision changes. Mark ready and report the PR URL, reviewed commit, and any verification gaps. The maintainer owns merge.

Use three distinct agent identities. Where the spawn interface accepts only a task and fork mode, start each with no history using its configured model (and reasoning effort when supported) as spawn overrides, and explicitly supply the corresponding trusted `.codex/agents/issue-*.toml` or `.gemini/agents/issue-*.md` instructions. Require read-only review in either invocation mode. If independent execution is unavailable, report the blocker.
