# GitHub wiki updates

These Markdown files are replacement pages for the public [NEventStore wiki](https://github.com/NEventStore/NEventStore/wiki). They were reviewed against core release 10.2.1 and wiki revision `9f722d6a62558a208583fe369c7a8bef455cf19c`.

GitHub stores the wiki in a separate Git repository. Merging a pull request here does not publish the wiki. After review and merge:

1. Clone `https://github.com/NEventStore/NEventStore.wiki.git` and check the current `master` revision. If pages changed since the baseline, reconcile those changes before copying replacements.
2. Copy only the page files changed by the approved pull request into the wiki checkout using the same filenames. Do not copy this README. Preserve other pages and the sidebar unless the PR explicitly changes them.
3. Review the wiki diff and internal links. Commit and push normally to the wiki's `master` branch using the repository's authorized credential. Do not force-push. Verify the affected pages in GitHub after publication.

See [GitHub's wiki editing instructions](https://docs.github.com/en/communities/documenting-your-project-with-wikis/adding-or-editing-wiki-pages#editing-wiki-pages-locally).
