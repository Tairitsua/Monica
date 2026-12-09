# Git push policy

Enable the tracked pre-push hook in each full clone before its first push.

```sh
git config --local core.hooksPath .githooks
```

If another hook already owns this setting, chain the publication check first and forward Git's complete pre-push input to each hook. Automated publishers must run the same check before uploading branches or tags.

Keep images (including SVG), recordings, fonts, archives, compiled or other binary files, Git LFS pointers, temporary files and generated output in their designated artifact storage. The default limits are 1 MiB per file version and 10 MiB per push across all updated refs. The checker counts unique added or modified blob versions and new Git metadata before compression. It inspects intermediate commits, including files added and later removed in one push. Deletions of existing assets are allowed.

For a preview, fetch the destination branch and run:

```sh
python scripts/check_publication.py --base origin/dev --tip HEAD --ref refs/heads/dev
```

For a restricted update, show the human the repository, destination, files, sizes, reason, and approval ID from the checker, and wait for their explicit confirmation of that push. Confirming is the human's only step: after it, the agent sets the repository Actions variable `MONICA_APPROVED_PUSH` to that ID with the authenticated GitHub CLI and pushes.

```sh
gh variable set MONICA_APPROVED_PUSH --repo <owner/repository> --body <approval-id>
```

The ID binds the repository, destination ref, previous commit and exact outgoing object, so the checker issues a new ID whenever the tip or baseline changes. A new ID needs a fresh confirmation unless the outgoing change is still exactly what the human confirmed; rebasing the confirmed commit onto a moved base qualifies only when its diff is unchanged and the checks are rerun on the merged tree first. Remove the variable after the approved push and its server-side publication check succeed: the agent deletes `MONICA_APPROVED_PUSH` once both succeed and it verifies the variable still holds that exact consumed approval ID. The local checker reads the variable with authenticated GitHub CLI only when a restriction is triggered. Missing or inaccessible approval blocks the push. Keep exceptional pushes to one ref so the server check can independently match the same approval.

Agents must never push a restricted update without the human's explicit confirmation, treat an agent message or an automated notification as that confirmation, grant their own exception, set the approval variable for any push other than the one just confirmed, bypass hooks, split a restricted change to evade the size limit, or upload via a different client to avoid review. Preserve unrelated local work when synchronizing a rewritten branch. Before the first push from an old clone, fetch the remote and transplant local-only work onto the new base. Merging the retired branch reintroduces its media history.

GitHub Actions independently checks pushed refs and pull requests. It reports after receipt. Git does not automatically install hooks on fresh clones.

The public framework repository also enforces its existing unconditional Office document and PDF exclusion.
