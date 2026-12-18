namespace Lilia.Tests.TestUtilities
{
    public sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public FakeTimeProvider(DateTimeOffset initialUtcNow)
        {
            _utcNow = initialUtcNow.ToUniversalTime();
        }

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta)
        {
            _utcNow = _utcNow.Add(delta);
        }

        public void SetUtcNow(DateTimeOffset utcNow)
        {
            _utcNow = utcNow.ToUniversalTime();
        }
    }
}
