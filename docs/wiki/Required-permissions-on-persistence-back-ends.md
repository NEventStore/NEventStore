Permissions depend on the provider version, database engine, configured schema and operations the application uses. The old SQL Server 2008 R2 list is historical, not a verified current minimum.

- Treat schema or index creation as a deployment operation and account for the permissions required by that provider's initialization path.
- Give the runtime identity only the access its configured read and write operations require. Do not grant schema-creation privileges solely because an older example called `InitializeStorageEngine()`.
- Verify both initialization and representative runtime operations on an isolated database with the intended credentials. Use the [selected provider's repository](Supported-Persistence-Engines) to find its released setup, schema and tests.
