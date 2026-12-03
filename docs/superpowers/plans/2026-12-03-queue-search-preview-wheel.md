# Queue search and preview page navigation

**Goal:** Implement GitHub issues #27 and #28 and publish Drawing Renamer v1.14.0.

**Architecture:** Keep the existing WinUI queue projection and PDF preview pipeline. Add a testable search predicate and group filtering, and route vertical wheel input through the existing page selection method. No dependency changes.

**Scope:** Search original/new filenames, designation and title by case-insensitive substring, trimming the query. Preserve underlying queue items, checks and merge proposals. Show matching group members with their header, including collapsed groups while searching. A matching group output name shows all its members. Wheel up/down moves one page within the PDF bounds; Shift keeps horizontal scrolling, Ctrl keeps zooming, and horizontal wheels remain scrolling input. Do not navigate during rendering, file operations or region dragging.

## Tasks

- [x] Add search/group and wheel-boundary tests and observe the missing-feature failure.
- [x] Add `QueueSearch.cs` and `PreviewNavigation.cs`; link them into the existing test project.
- [x] Add an accessible search box, Ctrl+F and Escape; filter queue rendering and update search results after row changes. Explain that marked files remain marked when hidden.
- [x] Route preview wheel events from the sheet and scroll viewer, including handled events over the viewer background; reuse `SelectPageAsync`.
- [x] Update README and the application version to 1.14.0.
- [ ] Run a full Release build and suite; inspect the diff and publish a fresh portable package with SHA-256.
- [ ] Push a branch, merge the reviewed changes into main, publish and verify the GitHub release, and close the implemented issues.

## Review focus

- Empty query restores all files; no matches shows a clear message.
- Search preserves merge membership and the saved expand/collapse state.
- File edits and scanner additions update matching results without reentrant selection changes.
- A wheel event must not turn two pages, navigate beyond bounds or steal Ctrl/Shift interactions.
- The published executable version and ZIP checksum must match the release.

## Verification

- Full Release solution build: 0 warnings, 0 errors.
- Full suite after review fixes: 434 passed, 0 failed, 0 skipped (19 new test cases).
- Separate read-only review found and verified fixes for editor rebinding during typing and group collapse state during search. No remaining findings.
- Packaging and GitHub publication follow this source commit.
- GUI testing requires explicit user permission and was not performed. Pointer routing and real focus transitions have static review and build coverage only.
