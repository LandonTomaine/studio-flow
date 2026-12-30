# Branching and commits

Use trunk-based development. Fetch `origin` and create a short-lived branch from the latest `origin/main`, for example `feature/#42_hide_unavailable_titles` or `bugfix/#43_fix_search`. Reuse the existing branch and PR when resuming. Link the ticket to one PR against `main`. An independent reviewer approves; the author doesn’t merge without an explicit request.

Make routine local commits within the approved ticket. Use `#ticketnumber - short description`, for example `#42 - Hide unavailable titles`. If no ticket exists, omit the prefix. Don't amend or rewrite shared history without permission.
