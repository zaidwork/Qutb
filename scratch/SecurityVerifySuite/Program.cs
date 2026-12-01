using System.Text;
using AgencyManager.Core.Interfaces;
using AgencyManager.Infrastructure.Data;
using AgencyManager.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

Console.OutputEncoding = Encoding.UTF8;
int passed = 0;
int failed = 0;

void Assert(bool condition, string name, string? detail = null)
{
    if (condition)
    {
        Console.WriteLine($"[PASS] {name}");
        passed++;
    }
    else
    {
        Console.WriteLine($"[FAIL] {name}{(string.IsNullOrEmpty(detail) ? "" : " -> " + detail)}");
        failed++;
    }
}

string MakeTempRoot(string tag)
{
    var dir = Path.Combine(Path.GetTempPath(), $"AgencySecTest_{tag}_{Guid.NewGuid():N}");
    Directory.CreateDirectory(dir);
    return dir;
}

void CleanupDir(string dir)
{
    try
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }
    catch { }
}

// -------------------------------------------------------------------------
// 1. SecurityService: DPAPI + AesGcm AEAD + PBKDF2-SHA256 Password Hashing
// -------------------------------------------------------------------------
{
    var root1 = MakeTempRoot("sec1");
    var root2 = MakeTempRoot("sec2");
    try
    {
        var p1 = Path.Combine(root1, "primary");
        var b1 = Path.Combine(root1, "backup");
        var sec1 = new SecurityService(p1, b1);

        var p2 = Path.Combine(root2, "primary");
        var b2 = Path.Combine(root2, "backup");
        var sec2 = new SecurityService(p2, b2);

        const string secret = "كلمة سر حساسة P@ssw0rd!2026";
        var cipherA = sec1.EncryptSecret(secret);
        var cipherB = sec1.EncryptSecret(secret);

        Assert(cipherA.StartsWith("v2:", StringComparison.Ordinal), "T01 EncryptSecret uses v2 AEAD prefix", cipherA);
        Assert(sec1.TryDecryptSecret(cipherA, out var decA) && decA == secret, "T01b DecryptSecret recovers exact Unicode secret");
        Assert(cipherA != cipherB, "T02 Unique nonces per encryption (non-deterministic ciphertext)");

        // Tamper 1 character in payload
        var chars = cipherA.ToCharArray();
        var lastIdx = chars.Length - 2;
        chars[lastIdx] = chars[lastIdx] == 'A' ? 'B' : 'A';
        var tampered = new string(chars);
        Assert(!sec1.TryDecryptSecret(tampered, out _), "T03 AEAD rejects tampered ciphertext");

        // Independent installation keys (no hardcoded shared secret)
        Assert(!sec2.TryDecryptSecret(cipherA, out _), "T04 Distinct installations cannot decrypt each other's secrets");

        // Delete primary key file -> backup key restores master key seamlessly
        var primaryKeyFile = Path.Combine(p1, "vault_master.dpapi");
        if (File.Exists(primaryKeyFile)) File.Delete(primaryKeyFile);
        var sec1Reloaded = new SecurityService(p1, b1);
        Assert(sec1Reloaded.TryDecryptSecret(cipherA, out var decReloaded) && decReloaded == secret,
            "T05 Deleting primary DPAPI key recovers seamlessly from backup key");
        Assert(File.Exists(primaryKeyFile), "T05b Primary DPAPI key is self-healed on reload");

        // PBKDF2 Password hashing
        var h1 = sec1.HashPassword("Strong#Pass99");
        var h2 = sec1.HashPassword("Strong#Pass99");
        Assert(h1.StartsWith("pbkdf2-sha256$", StringComparison.Ordinal), "T06 Password hash uses PBKDF2-SHA256", h1);
        Assert(h1 != h2, "T06b Unique random salt per HashPassword invocation");
        Assert(sec1.VerifyPassword("Strong#Pass99", h1) && !sec1.VerifyPassword("WrongPass", h1),
            "T06c Constant-time PBKDF2 VerifyPassword validates accurately");
    }
    finally
    {
        CleanupDir(root1);
        CleanupDir(root2);
    }
}

// -------------------------------------------------------------------------
// 2. AdminPinService: Initial Setup, Redundancy, Tamper Detection, Lockout
// -------------------------------------------------------------------------
{
    var root = MakeTempRoot("pin");
    try
    {
        var primaryDir = Path.Combine(root, "local");
        var shadowDir = Path.Combine(root, "roaming");
        var dbPath = Path.Combine(root, "agency_test.db");

        // Initialize DB schema
        var dbOpts = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;
        var sec = new SecurityService(primaryDir, shadowDir);
        using (var db = new AppDbContext(dbOpts))
        {
            DbInitializer.Initialize(db, sec, seedDemoData: true);
        }

        DateTime fakeNowUtc = new(2026, 11, 26, 2, 0, 0, DateTimeKind.Utc);
        var storageOpts = new SecurityStorageOptions
        {
            PrimaryDirectory = primaryDir,
            ShadowDirectory = shadowDir,
            SqliteDbPath = dbPath
        };

        // T07: Fresh install requires initial setup and rejects 123456
        var pinSvc = new AdminPinService(sec, storageOpts, () => fakeNowUtc);
        Assert(pinSvc.NeedsInitialSetup, "T07 Fresh install requires initial setup");
        Assert(pinSvc.IsLocked, "T07b Starts locked");
        Assert(!pinSvc.VerifyAndUnlock("123456").Success, "T07c Rejects 123456 before setup");

        // T08: Initial setup rejects weak 123456
        var weakSetup = pinSvc.CompleteInitialSetup("123456");
        Assert(!weakSetup.Success, "T08 Initial setup rejects default 123456");

        // T09: Initial setup succeeds with custom PIN and generates recovery key
        var setupRes = pinSvc.CompleteInitialSetup("849203");
        Assert(setupRes.Success, "T09 CompleteInitialSetup succeeds with custom 6-digit PIN");
        Assert(!string.IsNullOrWhiteSpace(setupRes.RecoveryKey) && setupRes.RecoveryKey.StartsWith("AGY-", StringComparison.Ordinal),
            "T09b Recovery key generated", setupRes.RecoveryKey);
        Assert(!pinSvc.NeedsInitialSetup, "T09c NeedsInitialSetup cleared after enrollment");

        var keyFile = Path.Combine(primaryDir, "master_security.key");
        var shadowFile = Path.Combine(shadowDir, ".agency_shield.dat");
        Assert(File.Exists(keyFile) && File.Exists(shadowFile), "T09d Primary key file and shadow file created");

        var unlockOk = pinSvc.VerifyAndUnlock("849203");
        Assert(unlockOk.Success && !pinSvc.IsLocked, "T09e VerifyAndUnlock unlocks with custom PIN");

        // T10: Delete master_security.key ONLY -> MUST NOT revert to 123456!
        File.Delete(keyFile);
        var afterDeleteSvc = new AdminPinService(sec, storageOpts, () => fakeNowUtc);
        Assert(!afterDeleteSvc.NeedsInitialSetup, "T10 Deleting master_security.key does NOT revert to setup");
        Assert(!afterDeleteSvc.VerifyAndUnlock("123456").Success, "T10b 123456 STILL FAILS after deleting master_security.key");
        Assert(afterDeleteSvc.TamperHealNotice, "T10c TamperHealNotice alerts about missing file auto-heal");
        Assert(File.Exists(keyFile), "T10d master_security.key automatically healed on disk");
        Assert(afterDeleteSvc.VerifyAndUnlock("849203").Success, "T10e Custom PIN 849203 still unlocks cleanly");

        // T11: Delete BOTH master_security.key AND .agency_shield.dat -> SQLite preserves custom PIN!
        File.Delete(keyFile);
        File.Delete(shadowFile);
        var afterBothDeleteSvc = new AdminPinService(sec, storageOpts, () => fakeNowUtc);
        Assert(!afterBothDeleteSvc.VerifyAndUnlock("123456").Success, "T11 123456 fails when both key files deleted (SQLite holds guard)");
        Assert(afterBothDeleteSvc.VerifyAndUnlock("849203").Success, "T11b Custom PIN 849203 succeeds from SQLite SecurityStates");
        Assert(File.Exists(keyFile) && File.Exists(shadowFile), "T11c Both key files self-healed");

        // T12: Corrupt master_security.key -> ignored and healed
        File.WriteAllText(keyFile, "CORRUPTED_OR_FORGED_555555");
        var afterCorruptSvc = new AdminPinService(sec, storageOpts, () => fakeNowUtc);
        Assert(!afterCorruptSvc.VerifyAndUnlock("555555").Success, "T12 Forged master_security.key rejected");
        Assert(afterCorruptSvc.VerifyAndUnlock("849203").Success, "T12b Valid custom PIN still intact");

        // T13: Tamper SQLite directly via raw SQL -> forged hash rejected by HMAC!
        using (var conn = new SqliteConnection($"Data Source={dbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE SecurityStates SET PinHash = @forged, Revision = 999;";
            cmd.Parameters.AddWithValue("@forged", sec.HashPassword("555555"));
            cmd.ExecuteNonQuery();
        }
        var afterSqlTamperSvc = new AdminPinService(sec, storageOpts, () => fakeNowUtc);
        Assert(!afterSqlTamperSvc.VerifyAndUnlock("555555").Success, "T13 Direct SQLite PinHash tampering rejected by HMAC");
        Assert(afterSqlTamperSvc.VerifyAndUnlock("849203").Success, "T13b Untampered shadow restores authentic PIN hash");

        // T15: Rollback protection
        var snapshotV1 = File.ReadAllText(keyFile);
        var changeRes = afterSqlTamperSvc.ChangePin("849203", "937164");
        Assert(changeRes.Success, "T15 ChangePin 849203 -> 937164 succeeds");
        File.WriteAllText(keyFile, snapshotV1); // restore stale key file
        var rollbackSvc = new AdminPinService(sec, storageOpts, () => fakeNowUtc);
        Assert(!rollbackSvc.VerifyAndUnlock("849203").Success, "T15b Rollback to older PIN rejected");
        Assert(rollbackSvc.VerifyAndUnlock("937164").Success, "T15c Highest valid Revision wins and resists rollback");

        // T16: Rate limiting & persistent lockout across service recreation
        var lockSvc = new AdminPinService(sec, storageOpts, () => fakeNowUtc);
        for (int i = 0; i < 5; i++)
        {
            var failRes = lockSvc.VerifyAndUnlock("000000");
            Assert(!failRes.Success, $"T16 Attempt {i + 1} wrong PIN rejected");
        }
        Assert(lockSvc.IsLockedOut, "T16b Lockout triggered after 5 failed attempts");
        // Even with CORRECT PIN while locked out, must fail!
        var correctDuringLockout = lockSvc.VerifyAndUnlock("937164");
        Assert(!correctDuringLockout.Success, "T16c Correct PIN rejected while locked out");

        // Recreate service immediately (simulating app restart to bypass lockout)
        var restartedLockSvc = new AdminPinService(sec, storageOpts, () => fakeNowUtc);
        Assert(restartedLockSvc.IsLockedOut, "T16d Lockout persists across restarts");
        Assert(!restartedLockSvc.VerifyAndUnlock("937164").Success, "T16e Still locked out on fresh instance");

        // Advance clock past lockout window -> correct PIN succeeds and resets failure count
        fakeNowUtc = fakeNowUtc.AddMinutes(2);
        var postLockoutSvc = new AdminPinService(sec, storageOpts, () => fakeNowUtc);
        Assert(postLockoutSvc.VerifyAndUnlock("937164").Success, "T16f Unlocks cleanly once lockout expires");

        // T17: Recovery key rotation and reset
        var badRecover = postLockoutSvc.ResetPinWithRecoveryKey("AGY-WRONG-KEY00-00000-00000", "741852");
        Assert(!badRecover.Success, "T17 Invalid recovery key rejected");
        var goodRecover = postLockoutSvc.ResetPinWithRecoveryKey(setupRes.RecoveryKey!, "741852");
        Assert(goodRecover.Success && !string.IsNullOrWhiteSpace(goodRecover.NewRecoveryKey) && goodRecover.NewRecoveryKey != setupRes.RecoveryKey,
            "T17b Valid recovery key resets PIN and rotates recovery key");
        Assert(!postLockoutSvc.ResetPinWithRecoveryKey(setupRes.RecoveryKey!, "654321").Success,
            "T17c Previous recovery key cannot be reused after rotation");
        Assert(postLockoutSvc.VerifyAndUnlock("741852").Success, "T17d New PIN 741852 active after recovery");

        // T19: RegenerateRecoveryKey requires valid current PIN and rotates key
        Assert(!postLockoutSvc.RegenerateRecoveryKey("000000").Success, "T19 Wrong PIN fails RegenerateRecoveryKey");
        var regenRes = postLockoutSvc.RegenerateRecoveryKey("741852");
        Assert(regenRes.Success && !string.IsNullOrWhiteSpace(regenRes.NewRecoveryKey) && regenRes.NewRecoveryKey != goodRecover.NewRecoveryKey,
            "T19b RegenerateRecoveryKey rotates key with valid PIN");
        Assert(!postLockoutSvc.ResetPinWithRecoveryKey(goodRecover.NewRecoveryKey!, "659321").Success,
            "T19c Old recovery key invalidated after RegenerateRecoveryKey");

        // T20: Reject legacy/unauthenticated ciphertext formats safely
        Assert(!sec.TryDecryptSecret("legacy-cbc-ciphertext-without-v2", out _), "T20 Legacy non-v2 ciphertext rejected safely");
        Assert(sec.DecryptSecret("legacy-cbc-ciphertext-without-v2") == "خطأ في فك التشفير", "T20b DecryptSecret returns safe localized error string");

        // T21: Pre-existing SQLite DB without SecurityStates gets migrated seamlessly via DbInitializer
        var legacyDbPath = Path.Combine(root, "legacy_upgrade.db");
        using (var conn = new SqliteConnection($"Data Source={legacyDbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "CREATE TABLE TeamMembers (Id TEXT PRIMARY KEY, FullName TEXT, Username TEXT, PasswordHash TEXT, Role INTEGER, Phone TEXT, Email TEXT, MonthlyRateOrSalary NUMERIC, IsActive INTEGER, CreatedAt TEXT); INSERT INTO TeamMembers VALUES ('11111111-1111-1111-1111-111111111111','Admin','admin','oldhash',0,'','','',1,'2026-01-01');";
            cmd.ExecuteNonQuery();
        }
        var legacyDbOpts = new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={legacyDbPath}").Options;
        using (var legacyDb = new AppDbContext(legacyDbOpts))
        {
            DbInitializer.Initialize(legacyDb, sec, seedDemoData: true);
            var tableCount = legacyDb.SecurityStates.Count();
            Assert(tableCount == 0, "T21 Pre-existing DB migrated safely to include empty SecurityStates table without losing TeamMembers");
            Assert(legacyDb.TeamMembers.Count() == 1, "T21b Existing TeamMembers preserved");
        }

        // T18: Multi-session scope isolation (two instances sharing storage)
        var sessionA = new AdminPinService(sec, storageOpts, () => fakeNowUtc);
        var sessionB = new AdminPinService(sec, storageOpts, () => fakeNowUtc);
        Assert(sessionA.VerifyAndUnlock("741852").Success, "T18 Session A unlocks");
        Assert(!sessionA.IsLocked && sessionB.IsLocked, "T18b Session B remains independently locked");

        // T14: Total destruction of all 3 PIN stores after setup -> Fail-Closed Tampered!
        File.Delete(keyFile);
        File.Delete(shadowFile);
        using (var conn = new SqliteConnection($"Data Source={dbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM SecurityStates;";
            cmd.ExecuteNonQuery();
        }
        var wipedSvc = new AdminPinService(sec, storageOpts, () => fakeNowUtc);
        Assert(!wipedSvc.NeedsInitialSetup, "T14 Total wipe after setup does NOT allow free re-enrollment");
        Assert(wipedSvc.IsTamperedLocked, "T14b Fail-Closed tamper lock triggered when all PIN stores missing");
        Assert(!wipedSvc.VerifyAndUnlock("123456").Success, "T14c 123456 never unlocks in Fail-Closed state");
        Assert(!wipedSvc.VerifyAndUnlock("741852").Success, "T14d Login refused in Fail-Closed state");

        // T14e: Even if all files in primary & shadow dirs are wiped, SQLite SecurityEpoch enforces Fail-Closed!
        SqliteConnection.ClearAllPools();
        foreach (var file in Directory.GetFiles(primaryDir)) File.Delete(file);
        foreach (var file in Directory.GetFiles(shadowDir)) File.Delete(file);
        var fullDirWipeSvc = new AdminPinService(new SecurityService(primaryDir, shadowDir), storageOpts, () => fakeNowUtc);
        Assert(!fullDirWipeSvc.NeedsInitialSetup && fullDirWipeSvc.IsTamperedLocked,
            "T14e Deleting both primary & shadow directories still triggers Fail-Closed via SQLite SecurityEpoch");
    }
    finally
    {
        CleanupDir(root);
    }
}

// -------------------------------------------------------------------------
// 3. T22: Legacy v1 master_security.key Upgrade Path (Reproducer for Fail-Closed Lockout Bug)
// -------------------------------------------------------------------------
{
    var legacyRoot = MakeTempRoot("legacy_v1");
    try
    {
        var pDir = Path.Combine(legacyRoot, "local");
        var sDir = Path.Combine(legacyRoot, "roaming");
        var dbPath = Path.Combine(legacyRoot, "legacy.db");
        Directory.CreateDirectory(pDir);

        // Simulate existing v1 Base64 ciphertext inside master_security.key prior to v2 hardening
        var legacyKeyFile = Path.Combine(pDir, "master_security.key");
        File.WriteAllText(legacyKeyFile, "LegacyBase64CiphertextWithoutJsonEnvelope==");

        var sec = new SecurityService(pDir, sDir);
        using (var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite($"Data Source={dbPath}").Options))
        {
            DbInitializer.Initialize(db, sec, seedDemoData: true);
        }

        var legacySvc = new AdminPinService(sec, new SecurityStorageOptions
        {
            PrimaryDirectory = pDir,
            ShadowDirectory = sDir,
            SqliteDbPath = dbPath
        });

        Assert(legacySvc.NeedsInitialSetup && !legacySvc.IsTamperedLocked,
            "T22 Pre-existing un-enrolled legacy v1 key enters Initial Setup cleanly instead of Fail-Closed lock");

        var enroll = legacySvc.CompleteInitialSetup("852963");
        Assert(enroll.Success && !legacySvc.IsTamperedLocked, "T22b Legacy installation completes v2 enrollment cleanly");
        Assert(legacySvc.VerifyAndUnlock("852963").Success, "T22c New v2 PIN unlocks cleanly after legacy migration");
        Assert(!legacySvc.VerifyAndUnlock("123456").Success, "T22d 123456 rejected after legacy migration");

        // Now after v2 enrollment, wiping/forging back to non-JSON must FAIL CLOSED!
        File.WriteAllText(legacyKeyFile, "AttackerReplacesWithFakeLegacyString==");
        File.Delete(Path.Combine(sDir, ".agency_shield.dat"));
        using (var conn = new SqliteConnection($"Data Source={dbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM SecurityStates;";
            cmd.ExecuteNonQuery();
        }
        var attackSvc = new AdminPinService(sec, new SecurityStorageOptions
        {
            PrimaryDirectory = pDir,
            ShadowDirectory = sDir,
            SqliteDbPath = dbPath
        });
        Assert(!attackSvc.NeedsInitialSetup && attackSvc.IsTamperedLocked,
            "T22e Post-enrollment overwrite with non-JSON string still triggers Fail-Closed lock");
    }
    finally
    {
        CleanupDir(legacyRoot);
    }
}

SecurityVerifySuite.FeatureTests.Run(Assert);
SecurityVerifySuite.ZaidTests.Run(Assert);
SecurityVerifySuite.ResilienceAndBatchTests.Run(Assert);
SecurityVerifySuite.AuditHardeningTests.Run(Assert);
SecurityVerifySuite.ZaidEvolutionTests.Run(Assert);
SecurityVerifySuite.AutoUpdaterTests.Run(Assert);
SecurityVerifySuite.OperationsAndFilterTests.Run(Assert);
SecurityVerifySuite.ContractAndArchiveTests.Run(Assert);

Console.WriteLine();
Console.WriteLine($"SecurityVerifySuite Summary: {passed} Passed, {failed} Failed");
return failed > 0 ? 1 : 0;
