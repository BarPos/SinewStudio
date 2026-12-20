using Sinew.Studio.Projects;
using Sinew.Studio.Views;

namespace Sinew.Studio.Tests;

public sealed class ProjectDatabasesTests
{
    [Fact]
    public void Reads_the_databases_of_sinew_sql_json()
    {
        var databases = ProjectDatabases.ParseDatabases("""
            {
              "databases": [
                { "name": "shop", "kind": "sqlite", "connection": "sqlite:/p/shop.db", "missingSecrets": [], "error": null },
                { "name": "wh", "kind": "unknown", "connection": "postgres://app:${WH}@db/wh", "missingSecrets": ["WH"], "error": "secret not set: WH" }
              ]
            }
            """);
        Assert.NotNull(databases);
        Assert.Equal(["shop", "wh"], databases.Select(d => d.Name));
        Assert.Null(databases[0].Error);
        Assert.Equal(["WH"], databases[1].MissingSecrets);
        Assert.Equal("secret not set: WH", databases[1].Error);
        Assert.Null(ProjectDatabases.ParseDatabases("error: unknown command 'sql'"));
    }

    [Fact]
    public void Reads_tables_and_the_cache()
    {
        var tables = ProjectDatabases.ParseTables("""
            {"database":"wh","tables":[{"schema":"crm","name":"people","kind":"view","columns":[{"name":"name","type":"text"}]},{"schema":null,"name":"a b","kind":"table","columns":[]}]}
            """);
        Assert.NotNull(tables);
        Assert.Equal("crm.people", tables[0].Shown);
        Assert.Equal("view", tables[0].Kind);
        Assert.Equal("text", tables[0].Columns[0].Type);
        Assert.Equal("\"a b\"", tables[1].Quoted);
        Assert.Equal("\"crm\".\"people\"", tables[0].Quoted);

        var cache = ProjectDatabases.ParseCache("""
            {"folder":"/p/.sinew/cache/sql","queries":[{"file":"/p/x.arrow","database":"shop","query":"select 1","cachedAt":"2026-12-20T19:00:00.0000000\u002B00:00","rows":2,"bytes":970}]}
            """);
        Assert.NotNull(cache);
        Assert.Equal(2, Assert.Single(cache).Rows);
        Assert.Equal(new DateTime(2026, 12, 20, 19, 0, 0, DateTimeKind.Utc), cache[0].CachedAt.ToUniversalTime());
    }

    [Fact]
    public void Writes_a_read_sql_line_that_sinew_can_parse()
    {
        var table = new DatabaseTableEntry("crm", "Order \"Lines\" {x}", "table", []);
        Assert.Equal("read sql wh \"select * from \\\"crm\\\".\\\"Order \\\"\\\"Lines\\\"\\\" \\{x\\}\\\" limit 1000\"", ProjectDatabases.ReadCode("wh", table));
        Assert.Equal("order_lines_x", DatabasesView.SafeName("Order \"Lines\" {x}"));
        Assert.Equal("t_2024", DatabasesView.SafeName("2024"));
        Assert.Equal("rows", DatabasesView.SafeName("--"));
    }
}
