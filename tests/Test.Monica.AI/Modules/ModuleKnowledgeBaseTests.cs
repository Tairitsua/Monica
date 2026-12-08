using Monica.Modules;

namespace Test.Monica.AI.Modules;

public sealed class ModuleKnowledgeBaseTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t")]
    [InlineData("storage\0file")]
    public void ValidateOptions_WhenStoragePathIsInvalid_ShouldRejectConfiguration(string? path)
    {
        var module = new ModuleKnowledgeBase();
        var invalidStatePath = new ModuleKnowledgeBaseOption { DocumentIndexStateStoreFilePath = path! };
        var invalidSourcePath = new ModuleKnowledgeBaseOption { UploadedDocumentSourceRootPath = path! };

        var stateError = Assert.Throws<ArgumentException>(() => module.ValidateOptions(invalidStatePath, profileName: null));
        Assert.Equal(nameof(ModuleKnowledgeBaseOption.DocumentIndexStateStoreFilePath), stateError.ParamName);
        var sourceError = Assert.Throws<ArgumentException>(() => module.ValidateOptions(invalidSourcePath, profileName: null));
        Assert.Equal(nameof(ModuleKnowledgeBaseOption.UploadedDocumentSourceRootPath), sourceError.ParamName);
    }
}
