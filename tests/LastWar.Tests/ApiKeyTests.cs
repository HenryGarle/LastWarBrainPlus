using LastWar.Storage;

namespace LastWar.Tests;

public class ApiKeyTests
{
    // An API key acts as the password it belongs to; it stops working when revoked, when its password is disabled
    // or deleted; only its hash is stored.
    [Fact]
    public void KeyResolvesToItsPasswordUntilRevoked()
    {
        var path = TestDb.Create();
        try
        {
            var store = new AccessStore(path);
            store.EnsureSchema();
            var (adminId, _) = store.Create("Automation owner", "admin");
            var (keyId, secret) = store.CreateApiKey(adminId, "sheet sync");
            Assert.StartsWith("lwb_", secret);
            Assert.Equal(adminId, store.ApiKeyOwner(secret)?.Id);
            Assert.True(store.ApiKeyOwner(secret)!.IsAdmin);
            Assert.Null(store.ApiKeyOwner("lwb_wrong"));
            Assert.Null(store.ApiKeyOwner(null));
            Assert.DoesNotContain(store.ApiKeys(), r => r.Values.Contains(secret));   // secret never listed

            store.Update(adminId, null, null, true);                                  // password disabled
            Assert.Null(store.ApiKeyOwner(secret));
            store.Update(adminId, null, null, false);
            Assert.NotNull(store.ApiKeyOwner(secret));

            store.DeleteApiKey(keyId);                                                // revoked
            Assert.Null(store.ApiKeyOwner(secret));

            var (_, s2) = store.CreateApiKey(adminId, "second");
            store.Delete(adminId);                                                    // password deleted: its keys go too
            Assert.Null(store.ApiKeyOwner(s2));
            Assert.Empty(store.ApiKeys());
        }
        finally { TestDb.Drop(path); }
    }
}
