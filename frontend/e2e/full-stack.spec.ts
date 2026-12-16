import path from "node:path";
import { expect, test, type Page } from "@playwright/test";

const FIXTURES_DIR = path.resolve(__dirname, "fixtures");
const PLANS_CSV = path.join(FIXTURES_DIR, "plans.csv");
const ACCOUNTS_CSV = path.join(FIXTURES_DIR, "accounts.csv");
const SUBSCRIPTIONS_CSV = path.join(FIXTURES_DIR, "subscriptions.csv");

function uniqueSuffix(): string {
  return `${Date.now()}-${Math.random().toString(36).slice(2, 8)}`;
}

async function registerUser(page: Page, email: string, password: string) {
  await page.goto("/register");
  await page.getByLabel("E-posta").fill(email);
  await page.getByLabel("Parola", { exact: true }).fill(password);
  await page.getByRole("button", { name: "Hesap Oluştur" }).click();
  await expect(page).toHaveURL(/\/tenants/, { timeout: 20_000 });
}

async function createAndActivateTenant(page: Page, name: string, slug: string) {
  await page.getByLabel("Çalışma alanı adı").fill(name);
  await page.getByLabel("Çalışma alanı adresi").fill(slug);
  await page.getByRole("button", { name: "Çalışma Alanı Oluştur", exact: true }).click();
  await expect(page).toHaveURL(/\/dashboard/, { timeout: 20_000 });
}

test.describe.serial("B2B Churn Intelligence full-stack E2E", () => {
  const suffix = uniqueSuffix();
  const ownerEmail = `owner-${suffix}@e2e.local`;
  const password = "e2e-strong-password-2026!";
  const tenantName = `E2E Workspace ${suffix}`;
  const tenantSlug = `e2e-ws-${suffix}`;

  test("main journey: register, tenant onboarding, CSV preview/apply, live dashboard, prediction run, Top-K recommendation, and outcome", async ({
    page,
  }) => {
    // 1-3. Register owner & create active tenant
    await registerUser(page, ownerEmail, password);
    await createAndActivateTenant(page, tenantName, tenantSlug);
    await expect(page.getByRole("heading", { name: "Genel Bakış" })).toBeVisible();

    // 4-5. Open /data-imports and upload 3 deterministic CSV fixtures
    await page.goto("/data-imports");
    await expect(page.getByRole("heading", { name: "Veri İçe Aktarma" })).toBeVisible();

    await page.locator("#input-plansFile").setInputFiles(PLANS_CSV);
    await page.locator("#input-accountsFile").setInputFiles(ACCOUNTS_CSV);
    await page.locator("#input-subscriptionsFile").setInputFiles(SUBSCRIPTIONS_CSV);

    // 6. Preview import and validate counts
    const previewResponsePromise = page.waitForResponse(
      (res) => res.url().includes("/api/data-imports/preview") && res.request().method() === "POST"
    );
    await page.getByRole("button", { name: "Önizleme Oluştur" }).click();
    const previewResponse = await previewResponsePromise;
    expect(previewResponse.status()).toBe(200);

    await expect(page.getByText("Önizleme Raporu (Veritabanına Yazılmadı)")).toBeVisible();
    await expect(page.getByText("5 / 0 / 5").first()).toBeVisible();

    // 7. Apply import via confirmation dialog
    await page.getByRole("button", { name: "Veritabanına Uygula" }).click();
    const applyResponsePromise = page.waitForResponse(
      (res) => res.url().includes("/api/data-imports/apply") && res.request().method() === "POST"
    );
    await page.getByRole("button", { name: "Evet, Uygula" }).click();
    const applyResponse = await applyResponsePromise;
    expect(applyResponse.status()).toBe(200);

    await expect(page.getByText("İçe Aktarma Tamamlandı")).toBeVisible();

    // 8. Verify live dashboard displays imported tenant data
    await page.goto("/dashboard");
    await expect(page.getByText("Toplam Hesap")).toBeVisible();
    await expect(page.getByRole("link", { name: /Hesaplar \(5\)/ })).toBeVisible();
    await expect(page.getByRole("link", { name: /Aktif Abonelikler \(5\)/ })).toBeVisible();

    // 9. Create a prediction run through the UI
    await page.goto("/prediction-runs");
    const simButton = page.getByRole("button", { name: "Tarihsel Simülasyon Başlat" });
    await expect(simButton).toBeEnabled({ timeout: 20_000 });
    await simButton.click();

    const simResponsePromise = page.waitForResponse(
      (res) =>
        res.url().includes("/api/prediction-runs/historical-simulation") &&
        res.request().method() === "POST"
    );
    await page.getByRole("button", { name: "Evet, Simülasyonu Başlat" }).click();
    const simResponse = await simResponsePromise;
    expect(simResponse.status()).toBe(201);

    const createdRun = (await simResponse.json()) as { id: string; status: string };
    expect(createdRun.status).toBe("completed");

    // 10. Open run results and verify returned predictions
    await page.goto(`/prediction-runs/${createdRun.id}/results`);
    await expect(page.getByRole("heading", { name: "Tahmin Sonuçları" })).toBeVisible();
    await expect(page.getByText("E2E-A1")).toBeVisible();
    await expect(page.getByText("E2E-A5")).toBeVisible();

    // 11. Generate Top-K intervention recommendations
    await page.goto(`/interventions?predictionRunId=${createdRun.id}`);
    await expect(page.getByRole("heading", { name: "Müdahale Önerileri ve Takip" })).toBeVisible();
    await page.locator("#interventions-topk-capacity").selectOption("20");

    const generatePromise = page.waitForResponse(
      (res) => res.url().includes("/recommendations/generate") && res.request().method() === "POST"
    );
    await page.getByRole("button", { name: "Üret" }).click();
    const generateRes = await generatePromise;
    expect([200, 201]).toContain(generateRes.status());

    // Open recommendation detail
    const recDetailLink = page.locator(`a[href^="/prediction-runs/${createdRun.id}/recommendations/"]`).first();
    await expect(recDetailLink).toBeVisible();
    await recDetailLink.click();
    await expect(page).toHaveURL(new RegExp(`/prediction-runs/${createdRun.id}/recommendations/`));

    // 12. Assign recommendation to self and perform allowed status transition
    const assignPromise = page.waitForResponse(
      (res) => res.url().includes("/assignee") && res.request().method() === "PATCH"
    );
    await page.getByRole("button", { name: "Bana Ata" }).click();
    expect((await assignPromise).status()).toBe(200);
    await expect(page.getByText("Atama başarıyla güncellendi.")).toBeVisible();

    const statusPromise = page.waitForResponse(
      (res) => res.url().includes("/status") && res.request().method() === "PATCH"
    );
    await page.getByLabel("Hedef Durum").selectOption("in_progress");
    await page.getByRole("button", { name: "Durumu Güncelle" }).click();
    expect((await statusPromise).status()).toBe(200);

    // 13. Record prediction outcome via results -> prediction detail UI
    await page.goto(`/prediction-runs/${createdRun.id}/results`);
    const predDetailLink = page.getByRole("link", { name: "Detay / Sonuç" }).first();
    await expect(predDetailLink).toBeVisible();
    await predDetailLink.click();
    await expect(page).toHaveURL(new RegExp(`/prediction-runs/${createdRun.id}/predictions/`));

    const outcomePromise = page.waitForResponse(
      (res) => res.url().includes("/outcome") && res.request().method() === "POST"
    );
    await page.getByLabel("Gözlemlenen Kayıp Durumu").selectOption("false");
    await page.getByRole("button", { name: "Sonucu Kaydet" }).click();
    expect((await outcomePromise).status()).toBe(201);

    // 14. Verify /model-versions loads real data, active model, governance status, and prototype disclaimer
    await page.goto("/model-versions");
    await expect(page.getByRole("heading", { name: "Model Sürümleri" })).toBeVisible();
    await expect(page.getByText(/Yönetişim Durumu ve Deneysel Prototip Kabul Bildirimi/)).toBeVisible();
    await expect(page.getByText(/0\.1952/)).toBeVisible();
    await expect(page.getByText(/0\.4927/)).toBeVisible();
    await expect(page.getByRole("table").getByText("gradient_boosting")).toBeVisible();
    await expect(page.getByText("Aktif", { exact: true }).first()).toBeVisible();
    await expect(page.getByText("Model Sürümü Detayı")).toBeVisible();
  });

  test("security: viewer role restrictions and cross-tenant isolation", async ({
    browser,
  }) => {
    const secSuffix = `${Date.now()}-${Math.floor(Math.random() * 10000)}`;
    const secOwnerEmail = `e2e-sec-owner-${secSuffix}@example.com`;
    const secViewerEmail = `e2e-sec-viewer-${secSuffix}@example.com`;
    const secOutsiderEmail = `e2e-sec-outsider-${secSuffix}@example.com`;
    const tenantAAccountExtId = `EXT-SEC-${secSuffix}`;
    const tenantAAccountName = `Secret Tenant A Account ${secSuffix}`;

    // 1. Register Tenant A owner, create Tenant A, and create an Account via UI
    const ownerCtx = await browser.newContext();
    const ownerPage = await ownerCtx.newPage();
    await registerUser(ownerPage, secOwnerEmail, password);
    await createAndActivateTenant(
      ownerPage,
      `Security Tenant A ${secSuffix}`,
      `sec-tenant-a-${secSuffix}`
    );

    await ownerPage.goto("/accounts/new");
    await ownerPage.locator("#create-external-account-id").fill(tenantAAccountExtId);
    await ownerPage.locator("#create-account-name").fill(tenantAAccountName);
    await ownerPage.locator("#create-segment").fill("Enterprise");
    await ownerPage.locator("#create-acquisition-channel").fill("Direct");
    await ownerPage.locator("#create-region").fill("EMEA");
    await ownerPage.locator("#create-account-created-date").fill("2025-01-15");

    const createAccountPromise = ownerPage.waitForResponse(
      (res) => res.url().includes("/api/accounts") && res.request().method() === "POST"
    );
    await ownerPage.getByRole("button", { name: "Hesabı Oluştur" }).click();
    const createAccountRes = await createAccountPromise;
    expect(createAccountRes.status()).toBe(201);
    const createdAccountBody = (await createAccountRes.json()) as { id?: string };
    const tenantAAccountId = createdAccountBody.id;
    expect(tenantAAccountId).toBeTruthy();

    // 2. Register viewer user in isolated context, then add as viewer to Tenant A
    const viewerRegCtx = await browser.newContext();
    const viewerRegPage = await viewerRegCtx.newPage();
    await registerUser(viewerRegPage, secViewerEmail, password);
    await viewerRegCtx.close();

    await ownerPage.goto("/settings/members");
    await ownerPage.locator("#member-add-email").fill(secViewerEmail);
    await ownerPage.locator("#member-add-role").selectOption("viewer");
    const addMemberPromise = ownerPage.waitForResponse(
      (res) => res.url().includes("/api/tenancy/members") && res.request().method() === "POST"
    );
    await ownerPage.getByRole("button", { name: "Üye Ekle" }).click();
    expect((await addMemberPromise).status()).toBe(201);
    await ownerCtx.close();

    // 3. Viewer logs in, selects Tenant A, and verifies read-only /data-imports & 403 on direct BFF call
    const viewerCtx = await browser.newContext();
    const viewerPage = await viewerCtx.newPage();
    await viewerPage.goto("/login");
    await viewerPage.getByLabel("E-posta").fill(secViewerEmail);
    await viewerPage.getByLabel("Parola", { exact: true }).fill(password);
    await viewerPage.getByRole("button", { name: "Giriş Yap" }).click();
    await expect(viewerPage).toHaveURL(/\/tenants|\/dashboard/, { timeout: 20_000 });

    if (viewerPage.url().includes("/tenants")) {
      await viewerPage.getByRole("button", { name: "Çalışma Alanını Aç" }).first().click();
      await expect(viewerPage).toHaveURL(/\/dashboard/, { timeout: 20_000 });
    }

    await viewerPage.goto("/data-imports");
    await expect(viewerPage.getByText(/Görüntüleyici \(viewer\) rolü/)).toBeVisible();
    await expect(viewerPage.getByRole("button", { name: "Önizleme Oluştur" })).toHaveCount(0);
    await expect(viewerPage.getByRole("button", { name: "Veritabanına Uygula" })).toHaveCount(0);

    // Direct BFF request from viewer session must be rejected with 403
    const bffStatus = await viewerPage.evaluate(async () => {
      const form = new FormData();
      form.append("plansFile", new Blob(["plan_id,plan_name\nP1,Pro\n"], { type: "text/csv" }), "plans.csv");
      form.append("accountsFile", new Blob(["account_id,created_at,region,segment,acquisition_channel\nA1,2024-01-01,EMEA,SMB,organic\n"], { type: "text/csv" }), "accounts.csv");
      form.append("subscriptionsFile", new Blob(["subscription_id,account_id,plan_id,started_at,ended_at,status,seats,mrr\nS1,A1,P1,2024-01-01,,active,1,10.00\n"], { type: "text/csv" }), "subscriptions.csv");
      const res = await fetch("/api/data-imports/preview", { method: "POST", body: form });
      return res.status;
    });
    expect(bffStatus).toBe(403);
    await viewerCtx.close();

    // 4. Outsider registers and creates Tenant B -> attempts to access Tenant A's Account via BFF & UI
    const outsiderCtx = await browser.newContext();
    const outsiderPage = await outsiderCtx.newPage();
    await registerUser(outsiderPage, secOutsiderEmail, password);
    await createAndActivateTenant(outsiderPage, `Outsider ${secSuffix}`, `outsider-${secSuffix}`);
    await expect(outsiderPage.getByRole("link", { name: /Hesaplar \(0\)/ })).toBeVisible();
    await expect(outsiderPage.getByRole("link", { name: /Aktif Abonelikler \(0\)/ })).toBeVisible();

    const crossTenantStatus = await outsiderPage.evaluate(async (accountId) => {
      const res = await fetch(`/api/accounts/${accountId}`);
      return res.status;
    }, tenantAAccountId);
    expect(crossTenantStatus).toBe(404);

    await outsiderPage.goto(`/accounts/${tenantAAccountId}`);
    await expect(outsiderPage.getByText(tenantAAccountName)).toHaveCount(0);
    await expect(outsiderPage.getByText(tenantAAccountExtId)).toHaveCount(0);
    await outsiderCtx.close();
  });
});
