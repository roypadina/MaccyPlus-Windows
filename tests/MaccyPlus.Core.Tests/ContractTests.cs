using System.Text.Json;
using System.Text.Json.Nodes;
using MaccyPlus.Core;

namespace MaccyPlus.Core.Tests;

public class ContractTests
{
    [Fact]
    public void ARuleOfTheMacKeepsItsShape()
    {
        const string json = """{"id":"6F1C2B54-2C57-4C0E-9B0B-0B8B7B9F6C11","schemaVersion":3,"name":"Send","enabled":true,"matchMode":"any","conditions":[],"actions":[{"id":"0E0B7A46-3F0B-4B8E-8C39-0B8B5B7C4E21","provider":"builtin.ntfy","params":{"topic":"sam-notes"},"shortcut":"cmd+shift+u"}],"autoRunDefault":false}""";
        var rule = JsonSerializer.Deserialize<ActionRule>(json)!;
        Assert.Equal(MatchMode.Any, rule.MatchMode);
        Assert.Equal("cmd+shift+u", rule.Actions[0].Shortcut);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(json.ToLowerInvariant()), JsonNode.Parse(JsonSerializer.Serialize(rule).ToLowerInvariant())));
    }
}
