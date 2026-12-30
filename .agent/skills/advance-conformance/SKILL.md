---
name: Advance WinUI A2UI Conformance
description: Advance this WinUI A2UI renderer to next upstream A2UI conformance, one conformance change at a time for atomic, incremental changes.
---

- Read `https://a2ui.org/llms.txt` to understand A2UI
- Read `docs/v1.0/architecture.md` to understand this A2UI WinUI renderer, `docs/v1.0/conformance.md` and `docs/v1.0/conformance-status.md` to understand current conformance procedure and status.
- Task: this a2ui-winui library conforms to upstream a2ui (available locally at `../a2ui`) on a specific pinned commit. You are to `fetch` latest from upstream a2ui and compare the v1.0 commits from pinned forward toward head until you find a conformance change. Stop if you reach latest on upstream `main` (hooray! nothing to do). Note we do not support server-side SDK features, only client-side rendering. Our pinned checkpoint is likely multiple conformance changes behind HEAD, so find the first one. 
- Do your work on the worktree `a2ui-winui-conformance`, branch `conformance` (should be cwd). 
- Give the identified conformance change a one-word identifier. 
- Create a document `specs/conformance-$identifier.md`. This is where you do the design work. Look at the upstream renderers for Swift, Web, Flutter. Have they implemented this conformance change? How do they do it? Remember our tenet: *Developer ergonomics and upstream API parity. We may diverge, but divergences must be warranted and documented.* Document how upstream solves it, how our winui renderer diverges, and your best assessment of if we can converge or if it breaks too much such that we should not conform (divergence should be rare but nonzero). Current documented divergences: `docs/v1.0/conformance-gaps.md` -- if you think we cannot do it, update this document and skip design/build steps.
- Start the document with an introduction, which answers, one paragraph each:
	- What is the conformance change? Why is it necessary?
	- How does upstream web/swift/flutter implement the change?
	- How do we in a2ui-winui implement the change? How do we follow/differ from upstream?
- Evolve your design document to a concrete implementation plan: specific file:line changes to update, message contracts, important class outlines, and a markdown checklist of work to do (phased if necessary). Define tests, success criteria, as checklist items.
- Then, build it. Keep the checklist up to date as you build. You may use this Windows machine for local testing, including automated UI requiring keyboard & mouse.
- Update pins and conformance documentation to reflect your change, assuming I merge it into main. 
- Use a few narrowly scoped subagents for self-contained units of work. Give each agent exact files, allowed edits, exclusions, and a soft turn/tool-call limit. Prohibit broad exploration, duplicate research, and dependency installs. Require concise, evidence-based reports with partial findings on timeout. Do not wait indefinitely on stuck agents or treat turn-limited output as complete. Verify agent edits and run critical tests directly. Use a fresh, bounded final reviewer only after implementation and verification are complete. If an agent exceeds its budget or repeatedly makes no progress, steer it to stop and report; terminate it if necessary. Prefer direct fixes for compile or test failures. Optimize not for parallelism but avoiding context exhaustion. Do not poll subagents, use `get_subagent_result(..., wait:true)` or `yield_to_subsessions` as appropriate for the tools you have installed. 
- After build, after all of the checklist items are complete, invoke a final fresh subagent to assess the work against the conformance suite and upstream Flutter, Swift and Web rendering implementations. Have it update the design document with its findings. 
- You may commit on the `conformance` branch *only*. Do not merge to main or alter main. Use conventional commit format with a one-line headline followed by a markdown list of key changes. Tag the commit with `conformance-$identifier` so that I may find your signed-off, committed work, as an atomic unit. 
- Then you are complete. Provide a final, one-paragraph summary with links to relevant files.
