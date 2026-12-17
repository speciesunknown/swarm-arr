# 002: a teapot demo, built by a coder, a reviewer and a tester

Asked for (2026-12-17): a graphics demo in C# and OpenGL. On-screen text shaped with HarfBuzz. Rotating teapots with
different materials: one super glossy plastic, one metal. Forward+ lighting (tiled, chosen over plain forward).
Requirements and test evidence (screenshots) in a shared memory, and the coding standards there too. Brains for a
coder, a code reviewer and a tester, all three started (opus). The code lives in `C:\projects\teapots`, a repo of its own.

## Steps

- [x] Start the published set and test it (CLIs, server, GraphQL, web view)
- [x] `C:\projects\teapots`: git repo, .gitignore, README stub, `.claude/settings.json` letting agents build, test and commit
- [x] Shared memory `teapots`: requirement, standard, evidence, finding structures; requirements and standards filled in
- [x] Coding rules the user asked for (2026-12-17): never throw away errors; GL errors `+=` into a GlErrors struct that throws
- [x] Brains `coder`, `reviewer`, `tester` (files in `brains/`), each sharing `teapots`
- [x] The user trusts `C:\projects\teapots` (runs `claude` there once)
- [x] swarm-arr bug found on the way: an agent listed by claude before its process exists showed as `ended` (and so
      wasn't stopped by `signal stop`). Fixed in source with a test, all suites pass; needs a human publish
- [x] User's rule: end-of-sprint report with a UAT checklist (`report` structure; tester writes it, coder marks sprint ends, reviewer gives its verdict; briefings updated, agents told)
- [x] User's rule: requirements get a `stage` (backlog, current sprint, in progress, validating, ready for UAT); `status` is only the test result now (untested, passed, failed); existing records migrated, agents told
- [ ] Every past sprint has its report, and the reports keep coming
- [ ] Agents started, watched, nudged where stuck
- [ ] Done: every must requirement passed, with a screenshot I've looked at myself; no open blocker or major finding
- [ ] Agents stopped

## Verification

- `rememb-arr records list teapots requirement` shows every must at passed, each with evidence whose screenshot exists.
- I build and run the demo myself from a clean clone, and take my own screenshot.
- `swarm-arr agents list` shows none of the three running.
