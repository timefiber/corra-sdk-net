# Contributing

Thank you for helping. Issues and pull requests are welcome at https://github.com/timefiber/corra-sdk-net.
Report security issues privately as described in [SECURITY.md](SECURITY.md), never in a public issue.

- Requirements: the .NET 8 SDK (`global.json`), Python 3.9+ with `pip install -r generator/requirements.txt`
  for the generator.
- Build and test: `dotnet build Corra.sln -c Release` and `dotnet test Corra.sln -c Release`.
- Service clients, models, paginators and exceptions under `src/*/Generated` come from the contracts in
  `generator/contracts/`: change the generator or the contract, run `python3 generator/generate.py`, and
  commit the result. CI runs `generate.py --check`. Do not edit generated files by hand.
- Add or update a test for every change, and a `CHANGELOG.md` line under `[Unreleased]`.
- Never put real access keys, tokens or customer data in code, tests, samples or issues.
- Contributions are accepted under the Apache License 2.0 (see `LICENSE`).
