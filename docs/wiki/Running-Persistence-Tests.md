This page is for contributors. Run the core suite using the [core CI workflow](https://github.com/NEventStore/NEventStore/blob/develop/.github/workflows/ci.yml) as the reference for SDKs, test targets and platform limits. The shared persistence acceptance tests live in the core repository; database-backed tests are configured in the adapter repositories.

- [SQL provider tests](https://github.com/NEventStore/NEventStore.Persistence.SQL#how-to-run-unit-tests-locally)
- [MongoDB provider tests](https://github.com/NEventStore/NEventStore.Persistence.MongoDB#how-to-run-unit-tests-locally)

Use the adapter version under test for its connection settings and prerequisites. Run against a disposable test database, not a production store.
