namespace Lilia.Presentation.Configuration
{
    public sealed class FeatureFlagsOptions
    {
        public const string SectionName = "FeatureFlags";
        public bool EnableUnitManagement { get; set; } = false;
    }
}
