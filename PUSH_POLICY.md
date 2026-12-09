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

For a restricted update, show the human the repository, destination, files, sizes, reason, and approval ID from the checker. An authorized human can set the repository Actions variable `MONICA_APPROVED_PUSH` to that ID in GitHub Settings. The ID binds the repository, destination ref, previous commit and exact outgoing object. Changing the tip or baseline requires fresh approval. Remove the variable after the approved push and its server-side publication check succeed; an agent may delete `MONICA_APPROVED_PUSH` once both succeed and it verifies the variable still holds that exact consumed approval ID. The local checker reads the variable with authenticated GitHub CLI only when a restriction is triggered. Missing or inaccessible approval blocks the push. Keep exceptional pushes to one ref so the server check can independently match the same approval.

Agents must never grant their own exception, create or update the approval variable, bypass hooks, split a restricted change to evade the size limit, or upload via a different client to avoid review. Deleting a consumed `MONICA_APPROVED_PUSH` variable after its approved push and server-side publication check succeed (and verifying the stored value matches the consumed ID) is permitted. Preserve unrelated local work when synchronizing a rewritten branch. Before the first push from an old clone, fetch the remote and transplant local-only work onto the new base. Merging the retired branch reintroduces its media history.

GitHub Actions independently checks pushed refs and pull requests. It reports after receipt. Git does not automatically install hooks on fresh clones.

The public framework repository also enforces its existing unconditional Office document and PDF exclusion.
