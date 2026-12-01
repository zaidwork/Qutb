using System.Text.Json;
using AgencyManager.Core.Entities;
using AgencyManager.Core.Enums;
using AgencyManager.Core.Models;
using AgencyManager.Core.Services;
using AgencyManager.Infrastructure.Data;
using AgencyManager.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace SecurityVerifySuite;

public static class OperationsAndFilterTests
{
    public static void Run(Action<bool, string, string?> assert)
    {
        var root = Path.Combine(Path.GetTempPath(), $"AgencyOpsFilter_{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "ops_test.db");

        try
        {
            var sec = new SecurityService(Path.Combine(root, "p"), Path.Combine(root, "b"));
            var opts = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;

            Guid clientId;
            Guid contractId;
            Guid checkId;

            using (var initDb = new AppDbContext(opts))
            {
                DbInitializer.Initialize(initDb, sec, seedDemoData: false);

                var client = new Client
                {
                    FullName = "شركة النور التجريبية",
                    CompanyName = "النور",
                    Phone = "0599888777",
                    Email = "alnoor@test.local"
                };
                initDb.Clients.Add(client);

                var contract = new Contract
                {
                    ContractNumber = "CNT-CHK-001",
                    Title = "حملة تسويق وهوية",
                    ClientId = client.Id,
                    TotalAmount = 5000m,
                    Status = ContractStatus.Active,
                    StartDate = DateTime.Today.AddDays(-10),
                    DeliveryDeadline = DateTime.Today.AddDays(20)
                };
                initDb.Contracts.Add(contract);

                var check = new BankCheck
                {
                    CheckNumber = "CHK-9001",
                    BankName = "بنك فلسطين",
                    BranchName = "الفرع الرئيسي",
                    DrawerName = "شركة النور",
                    ClientId = client.Id,
                    ContractId = contract.Id,
                    Amount = 2000m,
                    ReceivedDate = DateTime.Today.AddDays(-2),
                    DueDate = DateTime.Today.AddDays(5),
                    Status = CheckStatus.InVault,
                    Notes = "شيك قيد الاختبار"
                };
                initDb.BankChecks.Add(check);
                initDb.SaveChanges();

                clientId = client.Id;
                contractId = contract.Id;
                checkId = check.Id;
            }

            // O01: Clear check -> Edit & revert Cleared -> InVault reverses confirmed payment and restores balance -> Edit & re-clear syncs amount
            {
                using var db = new AppDbContext(opts);
                var chk = db.BankChecks.First(c => c.Id == checkId);
                var clearedPayment = AgencyOperationsHelper.ClearCheckToPayment(db, chk);
                db.SaveChanges();

                var confirmedCount1 = db.PaymentRecords.Count(p => p.BankCheckId == checkId && p.IsConfirmed);
                var snapAfterClear = FinancialLedgerService.Compute(
                    db.Clients.AsNoTracking().ToList(),
                    db.Contracts.AsNoTracking().ToList(),
                    db.PaymentRecords.AsNoTracking().Where(p => p.IsConfirmed).ToList());
                var clientAfterClear = snapAfterClear.GetClient(clientId);

                assert(clearedPayment != null &&
                       chk.Status == CheckStatus.Cleared &&
                       confirmedCount1 == 1 &&
                       clientAfterClear.TotalPaid == 2000m &&
                       clientAfterClear.OutstandingDebt == 3000m,
                    "O01a ClearCheckToPayment sets Cleared status, confirms payment, and updates client ledger balance",
                    $"status={chk.Status}, paid={clientAfterClear.TotalPaid}, debt={clientAfterClear.OutstandingDebt}");

                var editedValues = new BankCheck
                {
                    CheckNumber = "CHK-9001-REV",
                    BankName = "بنك القدس",
                    BranchName = "رام الله",
                    DrawerName = "شركة النور المحدثة",
                    ClientId = clientId,
                    ContractId = contractId,
                    Amount = 2500m,
                    ReceivedDate = DateTime.Today,
                    DueDate = DateTime.Today.AddDays(12),
                    Notes = "خطأ في التوثيق قبل التسليم الفعلي"
                };

                int reversedCount = AgencyOperationsHelper.UpdateCheckWithSync(
                    db, chk, editedValues, CheckStatus.InVault, "إرجاع إلى غير مستلم بعد");
                db.SaveChanges();

                var confirmedAfterRevert = db.PaymentRecords.Count(p => p.BankCheckId == checkId && p.IsConfirmed);
                var unconfirmedAfterRevert = db.PaymentRecords.Count(p => p.BankCheckId == checkId && !p.IsConfirmed);
                var snapAfterRevert = FinancialLedgerService.Compute(
                    db.Clients.AsNoTracking().ToList(),
                    db.Contracts.AsNoTracking().ToList(),
                    db.PaymentRecords.AsNoTracking().Where(p => p.IsConfirmed).ToList());
                var clientAfterRevert = snapAfterRevert.GetClient(clientId);

                assert(reversedCount == 1 &&
                       chk.Status == CheckStatus.InVault &&
                       chk.CheckNumber == "CHK-9001-REV" &&
                       chk.BankName == "بنك القدس" &&
                       chk.Amount == 2500m &&
                       confirmedAfterRevert == 0 &&
                       unconfirmedAfterRevert == 1 &&
                       clientAfterRevert.TotalPaid == 0m &&
                       clientAfterRevert.OutstandingDebt == 5000m,
                    "O01b UpdateCheckWithSync reverts Cleared -> InVault, updates fields, cancels confirmed payment, and restores debt",
                    $"rev={reversedCount}, status={chk.Status}, conf={confirmedAfterRevert}, paid={clientAfterRevert.TotalPaid}, debt={clientAfterRevert.OutstandingDebt}");

                var reclearValues = new BankCheck
                {
                    CheckNumber = chk.CheckNumber,
                    BankName = chk.BankName,
                    BranchName = chk.BranchName,
                    DrawerName = chk.DrawerName,
                    ClientId = clientId,
                    ContractId = contractId,
                    Amount = 2500m,
                    ReceivedDate = chk.ReceivedDate,
                    DueDate = chk.DueDate,
                    Notes = "تم التحصيل لاحقاً"
                };
                AgencyOperationsHelper.UpdateCheckWithSync(db, chk, reclearValues, CheckStatus.Cleared);
                db.SaveChanges();

                var reclearedPaid = FinancialLedgerService.Compute(
                    db.Clients.AsNoTracking().ToList(),
                    db.Contracts.AsNoTracking().ToList(),
                    db.PaymentRecords.AsNoTracking().Where(p => p.IsConfirmed).ToList()).GetClient(clientId).TotalPaid;

                assert(chk.Status == CheckStatus.Cleared && reclearedPaid == 2500m,
                    "O01c Re-clearing edited check via UpdateCheckWithSync re-confirms payment with new amount (2500)",
                    $"status={chk.Status}, paid={reclearedPaid}");
            }

            // O02: ZaidToolCatalog sensitivity rules for manage_check
            {
                bool sAdd = ZaidToolCatalog.IsSensitiveInvocation("manage_check", JsonDocument.Parse("""{"action":"add"}""").RootElement);
                bool sDeposit = ZaidToolCatalog.IsSensitiveInvocation("manage_check", JsonDocument.Parse("""{"action":"deposit"}""").RootElement);
                bool sUpdatePlain = ZaidToolCatalog.IsSensitiveInvocation("manage_check", JsonDocument.Parse("""{"action":"update","bank_name":"البنك العربي"}""").RootElement);
                bool sUpdateWithStatus = ZaidToolCatalog.IsSensitiveInvocation("manage_check", JsonDocument.Parse("""{"action":"update","status":"InVault"}""").RootElement);
                bool sRevert = ZaidToolCatalog.IsSensitiveInvocation("manage_check", JsonDocument.Parse("""{"action":"revert"}""").RootElement);
                bool sInVault = ZaidToolCatalog.IsSensitiveInvocation("manage_check", JsonDocument.Parse("""{"action":"in_vault"}""").RootElement);
                bool sSetStatus = ZaidToolCatalog.IsSensitiveInvocation("manage_check", JsonDocument.Parse("""{"action":"set_status","status":"InVault"}""").RootElement);

                assert(!sAdd && !sDeposit && !sUpdatePlain &&
                       sUpdateWithStatus && sRevert && sInVault && sSetStatus,
                    "O02 ZaidToolCatalog requires confirmation for manage_check revert/in_vault/set_status/status-update while keeping plain add/deposit/update direct",
                    $"add={sAdd}, dep={sDeposit}, upd={sUpdatePlain}, updStatus={sUpdateWithStatus}, rev={sRevert}, inv={sInVault}, set={sSetStatus}");
            }

            // O03: ZaidToolExecutor revert Cleared -> InVault via confirmation card & direct metadata update
            {
                using var db = new AppDbContext(opts);
                var exec = new ZaidToolExecutor(db, new PdfReportService(), new AgencyDocumentInfo { AgencyName = "Vivid Pulse" }, sec);

                var reqRes = exec.ExecuteToolCallAsync(
                    "manage_check",
                    JsonDocument.Parse("""{"action":"revert","check_number":"CHK-9001-REV","status":"InVault","notes":"رجعه غير مستلم"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();

                assert(reqRes.RequiresConfirmation && reqRes.PendingAction != null && !reqRes.Executed,
                    "O03a Zaid manage_check revert returns pending confirmation card before mutating ledger",
                    reqRes.Message);

                var confirmRes = exec.ConfirmPendingActionAsync(reqRes.PendingAction!, RoleType.Admin).GetAwaiter().GetResult();
                var chkNow = db.BankChecks.AsNoTracking().First(c => c.Id == checkId);
                var confPaysNow = db.PaymentRecords.AsNoTracking().Count(p => p.BankCheckId == checkId && p.IsConfirmed);

                assert(confirmRes.Executed && chkNow.Status == CheckStatus.InVault && confPaysNow == 0,
                    "O03b Confirming Zaid manage_check revert restores InVault status and cancels linked confirmed payment",
                    $"exec={confirmRes.Executed}, status={chkNow.Status}, confPays={confPaysNow}, msg={confirmRes.Message}");

                var metaRes = exec.ExecuteToolCallAsync(
                    "manage_check",
                    JsonDocument.Parse("""{"action":"update","check_number":"CHK-9001-REV","new_check_number":"CHK-9002","branch_name":"فرع البيرة"}""").RootElement,
                    RoleType.Admin).GetAwaiter().GetResult();
                var chkMeta = db.BankChecks.AsNoTracking().First(c => c.Id == checkId);

                assert(metaRes.Executed && chkMeta.CheckNumber == "CHK-9002" && chkMeta.BranchName == "فرع البيرة",
                    "O03c Zaid manage_check update edits check number & branch metadata cleanly",
                    $"exec={metaRes.Executed}, num={chkMeta.CheckNumber}, branch={chkMeta.BranchName}");
            }

            // O04: Desktop Razor, Web Portal TSX/TS & README regression contracts
            {
                var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

                var tasksRazor = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "TasksView.razor"));
                var checksRazor = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "ChecksView.razor"));
                var contractsRazor = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "ContractsView.razor"));
                var financeRazor = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "FinanceView.razor"));
                var clientsRazor = File.ReadAllText(Path.Combine(repoRoot, "src", "AgencyManager.Shared", "Pages", "ClientsView.razor"));
                var teamTsx = File.ReadAllText(Path.Combine(repoRoot, "web-portal", "src", "components", "TeamWorkspace.tsx"));
                var adminTsx = File.ReadAllText(Path.Combine(repoRoot, "web-portal", "src", "components", "AdminWorkspace.tsx"));
                var opsTsx = File.ReadAllText(Path.Combine(repoRoot, "web-portal", "src", "components", "AdminOperationsSection.tsx"));
                var readme = File.ReadAllText(Path.Combine(repoRoot, "README.md"));

                bool tasksOk = new[] { "\"all\"", "\"open\"", "\"pending\"", "\"in_progress\"", "\"under_review\"", "\"blocked\"", "\"overdue\"", "\"completed\"" }
                    .All(k => tasksRazor.Contains(k, StringComparison.Ordinal)) &&
                    tasksRazor.Contains("SelectedPriorityFilter") &&
                    tasksRazor.Contains("SelectedContractFilter");

                bool checksOk = checksRazor.Contains("OpenEditCheckModal") &&
                    checksRazor.Contains("UpdateCheckWithSync") &&
                    checksRazor.Contains("CheckStatus.InVault") &&
                    checksRazor.Contains("FilterDueSoonOnly");

                bool siblingsOk = contractsRazor.Contains("OpenEditContractModal") &&
                    contractsRazor.Contains("OpenEditLead") &&
                    financeRazor.Contains("OpenEditSubModal") &&
                    financeRazor.Contains("SubStatusFilter") &&
                    financeRazor.Contains("OpenEditExpenseModal") &&
                    financeRazor.Contains("ExpenseCategory.Marketing") &&
                    financeRazor.Contains("ExpenseCategory.Other") &&
                    clientsRazor.Contains("allConfirmedPays") &&
                    clientsRazor.Contains("PaymentStatusFilter") &&
                    clientsRazor.Contains("\"credit\"");

                bool portalOk = teamTsx.Contains("filterTeamTasks") &&
                    adminTsx.Contains("revertCheckStatusSupabase") &&
                    adminTsx.Contains("updateCheckDetailsSupabase") &&
                    opsTsx.Contains("export async function revertCheckStatusSupabase") &&
                    opsTsx.Contains("export async function updateCheckDetailsSupabase");

                bool licenseOk = !readme.Contains("MIT License", StringComparison.OrdinalIgnoreCase) &&
                    readme.Contains("بإذن حصري وخطي", StringComparison.Ordinal);

                assert(tasksOk && checksOk && siblingsOk && portalOk && licenseOk,
                    "O04 Desktop Razor views, Web Portal TS/TSX workspaces, and exclusive proprietary README pass regression checks",
                    $"tasks={tasksOk}, checks={checksOk}, siblings={siblingsOk}, portal={portalOk}, license={licenseOk}");
            }
        }
        finally
        {
            try
            {
                SqliteConnection.ClearAllPools();
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
            catch { }
        }
    }
}
