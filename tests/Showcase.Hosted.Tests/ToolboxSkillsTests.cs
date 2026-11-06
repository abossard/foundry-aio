using Xunit;

namespace Showcase.Hosted.Tests;

public sealed class ToolboxSkillsTests
{
    private const string Project = "https://foundry.example/api/projects/showcase";

    [Theory]
    [InlineData(Project, "17", "https://foundry.example/api/projects/showcase/toolboxes/showcase-tools/versions/17/mcp?api-version=v1")]
    [InlineData(Project + "/", "2026.10.31-2", "https://foundry.example/api/projects/showcase/toolboxes/showcase-tools/versions/2026.10.31-2/mcp?api-version=v1")]
    public void BuildsVersionPinnedToolboxEndpoint(string project, string version, string expected) =>
        Assert.Equal(new Uri(expected), ToolboxSkills.Endpoint(new(project, "showcase-tools", version, "showcase-guide")));

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("showcase-tools", "showcase-tools/3/showcase-guide")]
    public void ReadsPinOnlyWhenToolboxIsConfigured(string? toolbox, string? expected)
    {
        var environment = new Dictionary<string, string?>
        {
            ["SHOWCASE_TOOLBOX_NAME"] = toolbox, ["SHOWCASE_TOOLBOX_VERSION"] = "3", ["SHOWCASE_SKILL_NAME"] = "showcase-guide"
        };

        var pin = ToolboxSkills.ReadPin(Project, name => environment.GetValueOrDefault(name));

        Assert.Equal(expected, pin is null ? null : $"{pin.ToolboxName}/{pin.ToolboxVersion}/{pin.SkillName}");
    }

    [Theory]
    [InlineData("showcase-guide", "skill://showcase-guide/SKILL.md")]
    [InlineData("other", null)]
    public void FindsSkillResourceInIndex(string name, string? expected)
    {
        const string index = """
            {"skills":[{"name":"showcase-guide","type":"skill-md","description":"A guide.","url":"skill://showcase-guide/SKILL.md"}]}
            """;

        if (expected is null) Assert.Throws<InvalidDataException>(() => ToolboxSkills.FindSkillUri(index, name));
        else Assert.Equal(expected, ToolboxSkills.FindSkillUri(index, name));
    }

    [Theory]
    [InlineData("---\nname: g\ndescription: A guide.\n---\n\nLine one.\nLine two.\n", "A guide.", "Line one.\nLine two.")]
    [InlineData("---\r\nname: g\r\ndescription: Windows.\r\n---\r\nBody.", "Windows.", "Body.")]
    public void ParsesSkillMarkdown(string markdown, string description, string instructions) =>
        Assert.Equal((description, instructions), ToolboxSkills.ParseSkill(markdown));

    [Theory]
    [InlineData("No frontmatter.")]
    [InlineData("---\nname: g\n---\nBody.")]
    [InlineData("---\nname: g\ndescription: A guide.\n---\n\n")]
    public void RejectsMalformedSkillMarkdown(string markdown) =>
        Assert.Throws<InvalidDataException>(() => ToolboxSkills.ParseSkill(markdown));
}
