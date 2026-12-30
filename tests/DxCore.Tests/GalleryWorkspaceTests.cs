using System.Text.Json.Nodes;
using DxCore.Contracts;
using DxCore.Gallery;
using DxCore.Modules;
using Xunit;

namespace DxCore.Tests;

public class GalleryWorkspaceTests
{
    private sealed class MemoryConfig(JsonObject initial) : IConfigStore
    {
        private JsonObject _config = initial;
        public string AppDir => Path.GetTempPath();
        public JsonObject Load() => _config.DeepClone().AsObject();
        public void Save(JsonObject data) => _config = data.DeepClone().AsObject();
    }

    [Fact]
    public void LegacyPathsAppearInDefaultWorkspaceAndWorkspaceChangesSurviveReload()
    {
        var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var first = Directory.CreateDirectory(Path.Combine(folder, "one")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(folder, "two")).FullName;
        var marker = Path.Combine(first, "original.jpg");
        File.WriteAllBytes(marker, [1, 2, 3]);
        try
        {
            var store = new MemoryConfig(new JsonObject
            {
                ["gallery"] = new JsonObject
                {
                    ["roots"] = new JsonArray(JsonValue.Create(first)),
                    ["notes"] = new JsonObject { [marker] = "保留备注" },
                },
            });
            var workspaces = new GalleryWorkspaces(store);
            var legacy = Assert.Single(workspaces.List().Workspaces);
            Assert.Equal("默认工作区", legacy.Name);
            Assert.Equal(first, Assert.Single(workspaces.Paths(legacy.Id)));

            var created = workspaces.Save(new("商品素材", [second, first, second + Path.DirectorySeparatorChar]));
            Assert.Equal(new[] { second, first }, created.Paths);
            workspaces.Move(created.Id, -1);
            workspaces.Save(new("新品素材", [second], created.Id));

            workspaces = new GalleryWorkspaces(store);
            Assert.Equal(new[] { "新品素材", "默认工作区" }, workspaces.List().Workspaces.Select(item => item.Name));
            Assert.Equal(second, Assert.Single(workspaces.Paths(created.Id)));
            Assert.Equal(first, Assert.Single(workspaces.Paths(legacy.Id)));
            Assert.True(workspaces.AddPath(created.Id, first));
            Assert.False(workspaces.AddPath(created.Id, first));
            Assert.Equal(second, Assert.Single(workspaces.RemovePath(created.Id, first)));
            Assert.Equal(first, Assert.Single(workspaces.Paths(legacy.Id)));

            workspaces.Delete(legacy.Id);
            workspaces = new GalleryWorkspaces(store);
            Assert.Equal(created.Id, Assert.Single(workspaces.List().Workspaces).Id);
            Assert.Empty(workspaces.Paths(null));
            Assert.Equal("not_found", Assert.Throws<RpcException>(() => workspaces.Paths(legacy.Id)).Code);
            Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(marker));
            Assert.Equal("保留备注", store.Load()["gallery"]!["notes"]![marker]!.GetValue<string>());
        }
        finally { Directory.Delete(folder, true); }
    }
}
