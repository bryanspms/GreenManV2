using GreenMan.Core.Interfaces;
using GreenMan.Core.Models;
using Xunit;

namespace GreenMan.Core.Tests;

public class SmokeTests
{
    [Fact]
    public void PermissionMode_Defaults_Exist()
    {
        Assert.Equal(PermissionMode.Strict, Enum.Parse<PermissionMode>("Strict"));
        Assert.Equal(PermissionMode.WorkspaceAuto, Enum.Parse<PermissionMode>("WorkspaceAuto"));
    }

    [Fact]
    public void LlmRequest_Uses_Local_By_Default()
    {
        var req = new LlmRequest("qwen3-vl:4b", new[] { new ChatMessage("user", "ping") });
        Assert.Equal(ProviderKind.Local, req.Kind);
    }
}
