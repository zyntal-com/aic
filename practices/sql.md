---
extensions: .sql
words: sql, database, mysql, mariadb, postgres, postgresql, sqlite, mssql, query, table, migration, schema, index
---
## SQL and databases
- Look which database it is (MySQL, PostgreSQL, SQL Server, SQLite) and use its dialect.
- Parameters for all values. Names of tables and columns from user input only through a fixed list.
- Name the columns, no SELECT *. Explicit JOIN with ON. Clear aliases. Keywords in one style.
- Primary key on every table, foreign keys, NOT NULL where possible, UNIQUE and CHECK for the rules. The database guards what must always be true.
- Types that fit: DECIMAL for money, a date type for dates (UTC), utf8mb4 in MySQL, nvarchar in SQL Server when text can be anything.
- Indexes for foreign keys and for what WHERE, JOIN and ORDER BY use, with the equality columns first. No function around an indexed column in WHERE. Look at EXPLAIN when it matters.
- No queries in a loop: join, or fetch with IN. Paging by key for long lists, always with ORDER BY.
- Transactions around changes that belong together, short, always in the same order. Upsert instead of first looking and then inserting.
- Migrations: small, repeatable or guarded, with a way back. Never lose data: add, fill, switch, and remove later. UPDATE and DELETE always with WHERE.
- NULL is not equal to anything: IS NULL, and NOT EXISTS instead of NOT IN.
