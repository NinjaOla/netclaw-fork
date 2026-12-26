# Keep a fork current with Netclaw

This runbook is for a fork of `netclaw-dev/netclaw`. The fork is `origin`. The
Netclaw repository is `upstream`, and it is read-only.

## Set the remotes one time

```bash
git remote add upstream https://github.com/netclaw-dev/netclaw
git remote set-url --push upstream DISABLED-netclaw-upstream-is-read-only
git config remote.pushDefault origin
gh repo set-default <owner>/<fork>
```

The false push address makes each push to `upstream` fail. The `gh` default
makes `gh pr create` use the fork. Check both:

```bash
git push --dry-run upstream HEAD    # must fail
gh repo set-default --view          # must show the fork
```

## Get the Netclaw changes

```bash
git fetch upstream
gh repo sync <owner>/<fork> -b dev  # updates dev in the fork
git fetch origin
```

`gh repo sync` only moves the branch forward. It stops if the fork has its own
commits on `dev`. Keep your work on feature branches, so that this does not occur.

## Update a feature branch

Merge the base that the branch started from:

```bash
git merge upstream/dev
```

A branch from an open Netclaw feature branch uses that branch until Netclaw
merges it. For example: `git merge upstream/feature/config-v3-channel-shape`.

Caution: Netclaw squashes a pull request when it merges. After that merge,
move only your own commits to `dev`:

```bash
git rebase --onto upstream/dev <last upstream commit in your branch>
```

Run the build and the tests after each update.
