# Mandatory regression validation

Before reporting a change complete or pushing it, run **both** regression commands in [Running Tests](../backend/README.md#running-tests) from the repository root on Windows: the filtered Release backend suite and the frontend Node tests. A build, lint check, or targeted test alone is not sufficient.

Both suites must pass on the final changes. Rerun both after any further edits. If tests fail, are skipped, or cannot run, report the failure or blocker and do not push or report completion.

Report the backend and frontend test counts and outcomes separately.
