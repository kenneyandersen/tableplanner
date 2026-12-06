using System.Text.Json;
using Microsoft.JSInterop;
using TablePlanner.Core.Editing;

namespace TablePlanner.Web.Services;

/// <summary>
/// The group name rules saved from cleaning up group names (Groups page), in the browser for any project; the import
/// wizard applies them to the next guest list.
/// </summary>
public sealed class GroupNameRuleStore(IJSRuntime js)
{
    private const string Key = "tableplanner:group-name-rules";

    public async Task<List<GroupNameRule>> LoadAsync()
    {
        try
        {
            if (await js.InvokeAsync<string?>("localStorage.getItem", Key) is { Length: > 0 } json)
                return JsonSerializer.Deserialize<List<GroupNameRule>>(json) ?? [];
        }
        catch (Exception ex) when (ex is JSException or JsonException)
        {
        }
        return [];
    }

    public async Task SaveAsync(IEnumerable<GroupNameRule> rules)
    {
        try
        {
            await js.InvokeVoidAsync("localStorage.setItem", Key, JsonSerializer.Serialize(rules.ToList()));
        }
        catch (JSException)
        {
        }
    }
}
