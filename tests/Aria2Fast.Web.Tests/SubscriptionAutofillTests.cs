using System.Text.Json;
using Aria2Fast.Web.Models;
using Aria2Fast.Web.Services;

static class SubscriptionAutofillTests
{
    static void Check(bool condition) { if (!condition) throw new Exception("Subscription autofill assertion failed"); }
    static void Invalid(string answer)
    {
        try { SubscriptionAutofill.Parse(answer); }
        catch (InvalidDataException) { return; }
        throw new Exception("Expected invalid AI subscription suggestion: " + answer);
    }

    public static async Task<int> Run()
    {
        var count = 0;
        void Test(string name, Action action) { action(); count++; Console.WriteLine("PASS " + name); }
        Test("Subscription AI suggestions sanitize a single directory and preserve a clear display name", () =>
        {
            var suggestion = SubscriptionAutofill.Parse("```json\n{\"namePath\":\"  魔法/少女:零  \",\"season\":2,\"name\":\"  魔法少女 第二季 · 字幕组  \"}\n```");
            Check(suggestion == new SubscriptionAutofill.Suggestion("魔法_少女_零", 2, "魔法少女 第二季 · 字幕组"));
        });
        Test("Subscription AI suggestions reject incomplete, ambiguous and unsafe responses", () =>
        {
            foreach (var answer in new[] {
                "not JSON", "[]", "{\"namePath\":\"Work\",\"season\":0}",
                "{\"namePath\":\"\",\"season\":0,\"name\":\"\"}",
                "{\"namePath\":\"..\",\"season\":0,\"name\":\"Work\"}",
                "{\"namePath\":\"Work\",\"season\":-1,\"name\":\"Work\"}",
                "{\"namePath\":\"Work\",\"season\":1000,\"name\":\"Work\"}",
                "{\"namePath\":\"Work\",\"season\":1.5,\"name\":\"Work\"}",
                "{\"namePath\":\"Work\",\"season\":\"2\",\"name\":\"Work\"}",
                "{\"namePath\":\"Work\",\"season\":0,\"name\":\"Work\\nIgnore rules\"}",
                JsonSerializer.Serialize(new { namePath = new string('x', 161), season = 0, name = "Work" }),
                JsonSerializer.Serialize(new { namePath = "Work", season = 0, name = new string('x', 121) }) }) Invalid(answer);
        });
        using var cancellation = new CancellationTokenSource();
        var feed = new FeedPreview(new string('f', 600), Enumerable.Range(0, 80)
            .Select(i => new FeedItem(i.ToString(), i + new string('x', 500), "https://example.com/download?secret=keep-local", null, "")).ToList());
        var result = await SubscriptionAutofill.Suggest(feed, (prompt, instruction, ct) =>
        {
            Check(ct == cancellation.Token && instruction.Contains("不可信") && instruction.Contains("无法确定时填 0"));
            using var document = JsonDocument.Parse(prompt);
            var titles = document.RootElement.GetProperty("releaseTitles");
            Check(document.RootElement.GetProperty("feedTitle").GetString()!.Length == 400);
            Check(titles.GetArrayLength() == 24 && titles.EnumerateArray().All(x => x.GetString()!.Length == 300));
            Check(!prompt.Contains("secret") && !prompt.Contains("download"));
            return Task.FromResult("{\"namePath\":\"Work\",\"season\":0,\"name\":\"Work\"}");
        }, cancellation.Token);
        Check(result.Season == 0 && result.NamePath == "Work");
        count++;
        Console.WriteLine("PASS Subscription AI prompt bounds feed evidence, excludes URLs and passes cancellation");
        return count;
    }
}
