using FintechApp.Interfaces.Services;
using FintechApp.Requests.User;
using Microsoft.Extensions.DependencyInjection;

/// <summary>Add/Edit User field checks on the test copy: each case prints what the service returns.</summary>
static class UserCheck
{
    public static async Task<int> Run(IServiceProvider sp)
    {
        int bad = 0;
        string mobileBase = "98" + DateTime.Now.ToString("HHmmss");   // fresh mobiles per run

        async Task Insert(string label, string pan, string gst, bool expectOk, string? expectText = null, int n = 0)
        {
            using var scope = sp.CreateScope();
            var svc = scope.ServiceProvider.GetRequiredService<IUserService>();
            string r;
            try
            {
                r = await svc.Insert(new UserInsertRequest
                {
                    FirmName = "PAN check " + label, PersonName = "Test", MobileNumber = mobileBase + n.ToString("00"),
                    UserTypeID = 5, PANNo = pan, GSTNo = gst, AadharNo = "123412341234",
                }, 1, "127.0.0.1");
            }
            catch (Exception ex) { r = "THREW " + ex.GetBaseException().Message; }
            bool ok = r.Equals("OK", StringComparison.OrdinalIgnoreCase);
            bool pass = ok == expectOk && (expectText == null || r.Contains(expectText));
            if (!pass) bad++;
            Console.WriteLine($"{(pass ? "pass" : "FAIL")}  insert {label,-28} -> {r}");
        }

        async Task Update(string label, int userId, string pan, bool expectOk, string firm)
        {
            using var scope = sp.CreateScope();
            var svc = scope.ServiceProvider.GetRequiredService<IUserService>();
            string r;
            try { r = await svc.Update(new UserUpdateRequest { TargetUserID = userId, PANNo = pan, FirmName = firm }, 1); }
            catch (Exception ex) { r = "THREW " + ex.GetBaseException().Message; }
            bool ok = r.Equals("OK", StringComparison.OrdinalIgnoreCase);
            if (ok != expectOk) bad++;
            Console.WriteLine($"{(ok == expectOk ? "pass" : "FAIL")}  update {label,-28} -> {r}");
        }

        await Insert("GSTIN in PAN box", "27AAKCK9361A1Z5", "", false, "AAKCK9361A", 1);
        await Insert("9-char PAN", "ABCDE1234", "", false, "valid 10-character", 2);
        await Insert("bad PAN letters", "ABCD12345F", "", false, "valid 10-character", 3);
        await Insert("GST too long", "ABCDE1234F", "27AAKCK9361A1Z5X", false, "15 characters", 4);
        await Insert("valid PAN lowercase", "abcde1234f", "27ABCDE1234F1Z5", true, null, 5);
        await Insert("no PAN", "", "", true, null, 6);

        // User 12 has a 9-character PAN from before; sending it back unchanged must still save.
        string pan12;
        using (var scope = sp.CreateScope())
        {
            var repo = scope.ServiceProvider.GetRequiredService<FintechApp.Interfaces.Repositories.IUserRepository>();
            var u = await repo.GetUserById(12);
            pan12 = u!.PANNo;
        }
        await Update("old PAN sent back as is", 12, pan12, true, "Edited firm 12");
        await Update("PAN changed to GSTIN", 12, "27AAKCK9361A1Z5", false, "Edited firm 12");
        await Update("PAN changed to valid", 13, "PQRSX6789K", true, "Edited firm 13");

        Console.WriteLine($"usercheck: {bad} failed");
        return bad;
    }
}
