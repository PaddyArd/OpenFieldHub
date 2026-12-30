# Contributing

The [developer guide](docs/developer-guide.md) explains how the program is built and how to set it up. This page covers how to get a change in.

## Make a change

1. Make a branch from `main`.
2. Change the code, and add or adjust a test for it.
3. Run `dotnet test`.
4. Add an entry to the [change register](#change-register).
5. Update the guides if the change affects what they say, then run `docs/build-word.sh`.
6. Open a pull request. The **Build** workflow has to pass before it is merged.

## Change register

[CHANGELOG.md](CHANGELOG.md) is for people who use or run the program, so say what changes for them and leave out how it was coded.

- Add the entry in the same pull request as the change, under **Not released yet**.
- Put it under **Added**, **Changed**, **Fixed** or **Removed**. Anything that has to be done before an update goes under **Before you update**.
- The workflow fails if `src`, `packaging`, `Dockerfile` or `docker-compose.yml` changed and the register did not. If nobody would notice the change, such as a tidy-up of the code, put the label `no-register` on the pull request.

At a release, rename **Not released yet** to the version and date, and start a new empty section. The other steps are under *Release* in the developer guide.

## What must not be committed

- Device files, manuals and pictures from vendors. Tests use made-up samples.
- Siemens' `GSDTool.jar`, `gsd-tool.zip` or its templates.
- `.env`, passwords and real libraries.
- Built installers. The workflow makes them.

## Licence of contributions

What you contribute comes under the [Apache License 2.0](LICENSE), like the rest of the project. Only contribute what you have the right to give.

If you add a library or a font, or move to a new major version of one, add its licence text to `packaging/licences` and list it in [third-party software](docs/third-party.md). Its licence has to allow use in an Apache 2.0 program.

## Report a problem

Choose a form under [New issue](https://github.com/TheLooneyLab/OpenFieldHub/issues/new/choose). There is one for problems, one for device files that are read wrongly, and one for ideas. Ask questions under [Discussions](https://github.com/TheLooneyLab/OpenFieldHub/discussions).

Attach a device file only if its vendor allows that. Remove passwords, customer names and server addresses from what you post.

Do not put a security problem in an issue, because everyone can read it. [SECURITY.md](SECURITY.md) says how to report it in private.

## Behaviour

Everyone who takes part follows the [code of conduct](CODE_OF_CONDUCT.md).
