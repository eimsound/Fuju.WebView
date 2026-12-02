# Working on Fuju.WebView

Fuju.WebView puts web content in Fuju windows on each system's own engine (WebView2 on Windows, WKWebView on macOS and
iOS, WPE WebKit on Linux, the system WebView on Android), as a package built on Fuju's public API from the packages
published on nuget.org. Fuju itself, its rules in full and its documentation are in
[eimsound/Fuju](https://github.com/eimsound/Fuju); its `AGENTS.md` governs where this file says nothing. These are the owner's rules for anyone, agent or person, who changes this repository.
Where a rule answers a question, act on it instead of asking.

- **Fuju.WebView uses Fuju's public API only.** What it needs from Fuju and cannot get through it is a change to Fuju,
  made in its repository, not worked around here. The version of Fuju it builds against is the version of `Fuju.Sdk`
  in `global.json`, and nowhere else.
- **It follows Fuju's rules for its own assemblies**: Native AOT and trim safe, no reflection, native imports bound
  directly where `build/Fuju.WebView.targets` lists the library. That file reaches applications as the package's
  `buildTransitive/`; it must work there, outside this repository.

## What belongs in the repository

The repository holds what the product needs to be **built, shipped, and verified on every change by public CI**.
Everything else is **development activity**: do it, use what it tells you, leave nothing of it behind.

- **Checking something once is development activity.** A measurement, an experiment, a probe, a click-through, a
  capture of a system's values: run it from a scratch directory outside the repository, put its conclusion where it
  belongs (the code, a test, the guide), and delete the instrument and its output.
- **A test earns its place as a regression guard**: it can fail because of a later change somewhere else in the
  product. A check that could only fail when its own subject is edited did its work the first time it passed.
- **CI is the environment.** A script, a path or a setting that only works on one person's machines (a host name, a
  user directory, a desktop session, containers driven from a laptop) is that person's tool; keep it outside the
  repository.
- **Add things when they are needed.** A tool, an option or a fallback kept for a need that has not appeared is
  removed.
- **Clean up after yourself** on every machine you touch: scratch copies, test applications, registry keys, volumes,
  branches, worktrees.

## Verifying a change

- **Build warm, test narrow, test once.** Work in the one checkout so builds stay incremental; build only the project
  you are editing; never clean. At the end of the work run the tests you added plus the few existing ones the change
  could break, filtered, once; if one fails, fix it and re-run that one. Whole suites and Native AOT publishes are run
  at milestones, when the coordinator of the work decides, and when a check needs the published form.
- **Drive what can be driven.** Before calling behaviour done, exercise it for real where a tool can: press the
  controls through the accessibility interface or UI Automation, read the result back, put a real host or service in
  a throwaway container instead of trusting a stand-in you wrote. This has found real defects every time. It is
  development activity: none of it is committed.
- **What cannot be driven is done when it is written.** Other OS versions, real hardware, how something looks: finish,
  say in a sentence or two what was not checked, and move on. Work is treated as correct until someone shows it is
  not; the owner reports what breaks, and it is fixed then.
- **Trust a result once.** A run that passed is not repeated by the next person to look at the same code.

## Behaviour on each system

Fuju is published to each system as that system's kind of application; it is not identical everywhere.

- **A feature a system has is supported on that system and behaves as the system's own does**: its menus dismiss,
  track and theme the way that system's menus do, an application's lifetime follows the system's convention. Leave
  native behaviour as it is, and leave Fuju's drawn controls behaving as the Fluent controls they follow.
- **On a system without the feature, the same call does nothing and reports no error**, and the application can ask
  whether it is supported. Where doing nothing would leave the user with a dead gesture, Fuju's drawn equivalent takes
  its place.
- **The interface is described once** (one menu description, one notification, one icon) and each system shows it.
- **Probe for a capability, not a version.** Older systems lose features quietly and keep starting.
- **When a feature needs a companion to be usable** (a tray icon needs a way to bring the window back), add the
  companion in the same work and say so in the report.

## An application is its author's

Whatever the system or the user sees of an application built with Fuju carries the application's own declared name
and identifier: window and menu titles, notification and tray identity, registry keys, data and cache directories.
Fuju's name appears in none of them.

**Correct by default.** A default may cost bytes; it may not make ordinary code wrong (local time, text, input) to
save them. Size is won by leaving out what is unused, and an application that does not use a feature carries none of
it.

## Writing

- **Documents and comments say what the software does now**, and why where the reason is not obvious. A boundary is
  stated as behaviour ("On Linux the call does nothing"). What is planned lives in one roadmap; how something was
  found, measured or decided, and by whom and when, lives nowhere in the repository.
- **English** in code, comments, documents and commit messages.
- **Commits** go to `main`, small and logical, one line each: an imperative sentence, capitalised, without a full
  stop, prefix or tag, saying what changed and why where that is not obvious.

## Working with the owner

- **Find the principle behind an instruction and apply it everywhere it reaches**, in the same piece of work. One
  example from the owner stands for its whole class.
- **Decide and proceed.** Bring the owner what is theirs to decide (what the product promises, what becomes public,
  what is deleted for good) with a recommendation, and carry on with everything that does not depend on the answer.
- **Say so when the owner's instruction conflicts with a principle of theirs**; agreeing with a mistake costs more
  than the correction.
- **Report plainly and briefly**: the conclusion first, then what changed, then what was not checked. A possible
  problem that has not happened is mentioned once, in a line, and does not hold anything up.

## Where to look

- `samples/WebView`: an application using the package, made with `Fuju.Sdk` as an application is.
- In [eimsound/Fuju](https://github.com/eimsound/Fuju): `AGENTS.md`, `docs/contributing.md`, `docs/architecture.md`
  ("Coding rules") and `docs/diagnostics.md` (the `FUJU` checks this package is built with).
