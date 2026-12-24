using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Inkpact.Api.Pages;
using Inkpact.Api.Tests.Testing;
using Inkpact.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit.Abstractions;

namespace Inkpact.Api.Tests.Pages;

/// <summary>
/// How long it takes to delete a notebook of 5,000 pages for good (run 2.9b), and to read a trash of 2,000 pages. The deletion holds
/// the tree of its workspace, so it may not take minutes. Slow on purpose: see <see cref="SlowCollection"/>.
/// </summary>
[Collection(SlowCollection.Name)]
[Trait("Category", "Slow")]
public sealed class PageDeletionTimingTests(PostgresFixture postgres, ITestOutputHelper output) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task A_notebook_of_five_thousand_pages_goes_in_seconds()
    {
        await using var factory = new InkpactFactory(await postgres.CreateMigratedDatabaseAsync(pooled: true));
        var client = await factory.SignedInClientAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InkpactDbContext>();
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(2));
        var workspaceId = await db.Workspaces.Select(w => w.Id).SingleAsync();
        var userId = await db.Users.Select(u => u.Id).SingleAsync();

        // Two notebooks of 50 chapters of 99 pages, so that one stays, and 2,000 pages in the trash on their own; each with what a
        // page of a year has.
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO pages (id, workspace_id, parent_id, title, sort_key, created_at, updated_at, deleted_at, is_todo, content_text, file_text, version)
            SELECT md5('book' || b)::uuid, {workspaceId}, NULL, 'Book', 'a' || b, now(), now(), CASE WHEN b = 1 THEN now() END, false, '', '', 1
            FROM generate_series(1, 2) b;
            INSERT INTO pages (id, workspace_id, parent_id, title, sort_key, created_at, updated_at, is_todo, content_text, file_text, version)
            SELECT md5('chapter' || b || '-' || c)::uuid, {workspaceId}, md5('book' || b)::uuid, 'Chapter', 'a' || lpad(c::text, 4, '0'), now(), now(), false, '', '', 1
            FROM generate_series(1, 2) b, generate_series(1, 50) c;
            INSERT INTO pages (id, workspace_id, parent_id, title, sort_key, created_at, updated_at, is_todo, content_text, file_text, version)
            SELECT md5('page' || b || '-' || c || '-' || p)::uuid, {workspaceId}, md5('chapter' || b || '-' || c)::uuid, 'Page ' || p, 'a' || lpad(p::text, 4, '0'),
                   now(), now(), false, repeat('some words of a page ', 50), '', 1
            FROM generate_series(1, 2) b, generate_series(1, 50) c, generate_series(1, 99) p;
            INSERT INTO pages (id, workspace_id, title, sort_key, created_at, updated_at, deleted_at, is_todo, content_text, file_text, version)
            SELECT md5('trash' || p)::uuid, {workspaceId}, 'Trash', 'b' || lpad(p::text, 4, '0'), now(), now(), now(), false, '', '', 1
            FROM generate_series(1, 2000) p;
            """);
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO page_snapshots (page_id, state, state_vector, watermark, version, update_count, history_complete, updated_at)
            SELECT id, decode(repeat('ab', 4000), 'hex'), '\x00', 0, 1, 1, true, now() FROM pages;
            INSERT INTO page_updates (page_id, user_id, data, created_at)
            SELECT id, {userId}, decode(repeat('cd', 60), 'hex'), now() FROM pages, generate_series(1, 5);
            INSERT INTO page_updates_archive (seq, page_id, user_id, data, created_at, archived_at)
            SELECT row_number() OVER () + 1000000, id, {userId}, decode(repeat('cd', 60), 'hex'), now(), now() FROM pages, generate_series(1, 20);
            INSERT INTO page_versions (id, page_id, state, title, file_text, created_at, kind, payload_bytes)
            SELECT gen_random_uuid(), id, decode(repeat('ab', 4000), 'hex'), 'Version', '', now(), 'automatic', 4000 FROM pages, generate_series(1, 5);
            INSERT INTO page_activity (id, page_id, user_id, at, kind, by_import)
            SELECT gen_random_uuid(), id, {userId}, now(), 'moved', false FROM pages, generate_series(1, 5);
            ANALYZE;
            """);

        var clock = Stopwatch.StartNew();
        var trash = await client.GetFromJsonAsync<List<PageDto>>($"/api/workspaces/{workspaceId}/trash");
        var reading = clock.Elapsed;
        var book = trash!.Single(p => p.Title == "Book");
        (trash!.Count, book.PagesBelow).ShouldBe((2001, 5000));

        clock.Restart();
        var response = await client.DeleteJsonAsync($"/api/pages/{book.Id}");
        var deleting = clock.Elapsed;
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<DeletedPages>())!.Deleted.ShouldBe(5001);

        clock.Restart();
        (await client.DeleteJsonAsync($"/api/workspaces/{workspaceId}/trash")).StatusCode.ShouldBe(HttpStatusCode.OK);
        var emptying = clock.Elapsed;
        (await db.Pages.CountAsync()).ShouldBe(5001);

        // The rest of it with the workspace (run 2.9c), once there is another one to go to.
        (await client.PostJsonAsync("/api/workspaces", new { name = "Second" })).StatusCode.ShouldBe(HttpStatusCode.Created);
        var name = await db.Workspaces.Where(w => w.Id == workspaceId).Select(w => w.Name).SingleAsync();
        clock.Restart();
        (await client.DeleteJsonAsync($"/api/workspaces/{workspaceId}", new { name })).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var workspace = clock.Elapsed;
        (await db.Pages.CountAsync()).ShouldBe(0);

        output.WriteLine($"reading the trash {reading.TotalMilliseconds:F0} ms, deleting 5,001 pages {deleting.TotalMilliseconds:F0} ms, emptying 2,000 {emptying.TotalMilliseconds:F0} ms, the workspace with 5,001 {workspace.TotalMilliseconds:F0} ms");
        // Far above what it takes here, for a slow machine that does other things too; a missing index takes it past this.
        reading.ShouldBeLessThan(TimeSpan.FromSeconds(3));
        deleting.ShouldBeLessThan(TimeSpan.FromSeconds(30));
        emptying.ShouldBeLessThan(TimeSpan.FromSeconds(15));
        workspace.ShouldBeLessThan(TimeSpan.FromSeconds(30));
        NpgsqlConnection.ClearAllPools();
    }
}
