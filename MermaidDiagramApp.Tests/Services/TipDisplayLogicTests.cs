using Xunit;
using MermaidDiagramApp.Services;

namespace MermaidDiagramApp.Tests.Services;

/// <summary>
/// Unit tests for tip display logic.
/// Tests that tip shows on first run, doesn't show when preference is false,
/// and that dismissing tip saves preference.
/// </summary>
/// <remarks>
/// Every test uses its own <see cref="InMemoryKeyValueStore"/>. The parameterless constructor
/// reads and writes the shared <see cref="PortableKeyValueStore.Instance"/> settings file when the
/// test host is unpackaged, so a test that set the preference to false (here or in a test class
/// running in parallel) made <see cref="DefaultValue_IsTrue"/> fail intermittently.
/// </remarks>
public class TipDisplayLogicTests
{
    private readonly InMemoryKeyValueStore _store = new();

    private ShortcutPreferencesService CreateService() => new(_store);

    /// <summary>
    /// Test that tip shows on first run (when preference is true/default)
    /// </summary>
    [Fact]
    public void ShouldShowTip_WhenPreferenceIsTrue()
    {
        // Arrange
        var service = CreateService();
        service.SetShowTips(true);

        // Act
        var shouldShow = service.GetShowTips();

        // Assert
        Assert.True(shouldShow);
    }

    /// <summary>
    /// Test that tip doesn't show when preference is false
    /// </summary>
    [Fact]
    public void ShouldNotShowTip_WhenPreferenceIsFalse()
    {
        // Arrange
        var service = CreateService();
        service.SetShowTips(false);

        // Act
        var shouldShow = service.GetShowTips();

        // Assert
        Assert.False(shouldShow);
    }

    /// <summary>
    /// Test that dismissing tip saves preference
    /// </summary>
    [Fact]
    public void DismissingTip_SavesPreference()
    {
        // Arrange
        var service = CreateService();
        service.SetShowTips(true); // Initially show tips

        // Act - Simulate dismissing the tip
        service.SetShowTips(false);
        service.ClearCache(); // Force a read from the store, not the cache
        var shouldShowAfterDismiss = service.GetShowTips();

        // Assert
        Assert.False(shouldShowAfterDismiss);
    }

    /// <summary>
    /// Test that default value is true (show tips on first run)
    /// </summary>
    [Fact]
    public void DefaultValue_IsTrue()
    {
        // Arrange - nothing has been stored yet: first run
        var service = CreateService();
        service.ClearCache();

        // Act
        var defaultValue = service.GetShowTips();

        // Assert
        Assert.True(defaultValue);
        Assert.Equal(0, _store.Count); // Reading the default does not persist anything
    }

    /// <summary>
    /// Regression: a preference saved through another store must not leak into a fresh one.
    /// </summary>
    [Fact]
    public void DefaultValue_IsTrue_EvenAfterAnotherStoreSavedFalse()
    {
        // Arrange
        var other = new ShortcutPreferencesService(new InMemoryKeyValueStore());
        other.SetShowTips(false);

        // Act
        var defaultValue = CreateService().GetShowTips();

        // Assert
        Assert.True(defaultValue);
    }

    /// <summary>
    /// Test that preference persists within the same service instance
    /// </summary>
    [Fact]
    public void Preference_PersistsWithinInstance()
    {
        // Arrange
        var service = CreateService();
        service.SetShowTips(false);

        // Act - Check if preference persists within same instance
        var persistedValue = service.GetShowTips();

        // Assert
        Assert.False(persistedValue);

        // Act - Change preference and verify it persists
        service.SetShowTips(true);
        var updatedValue = service.GetShowTips();

        // Assert
        Assert.True(updatedValue);
    }

    /// <summary>
    /// Test that a saved preference is read back by a new service instance using the same store
    /// (i.e. it survives an app restart).
    /// </summary>
    [Fact]
    public void Preference_PersistsAcrossInstancesSharingStore()
    {
        // Arrange
        CreateService().SetShowTips(false);

        // Act
        var reloaded = CreateService().GetShowTips();

        // Assert
        Assert.False(reloaded);
    }
}
