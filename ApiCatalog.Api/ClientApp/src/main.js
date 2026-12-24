import { computed, createApp, onMounted, reactive, ref } from "vue";
import { HubConnectionBuilder, HubConnectionState } from "@microsoft/signalr";
import "./style.css";

createApp({
  setup() {
    const tab = ref("catalog");
    const isAdmin = ref(false);
    const notice = ref("");
    const noticeType = ref("info");
    const busy = ref(false);
    const products = ref([]);
    const total = ref(0);
    const options = reactive({ categories: [], brands: [] });
    const search = ref("");
    const category = ref("");
    const brand = ref("");
    const imports = ref([]);
    const currentImport = ref(null);
    const importErrors = ref([]);
    const bindings = ref([]);
    const currentIp = ref("");
    const auditEntries = ref([]);
    const uploadFile = ref(null);
    const editing = ref(null);
    const accessForm = reactive({ ipAddress: "", device: "", comment: "", ttlHours: 24 });
    const auditFilter = reactive({ ip: "", result: "", take: 100 });
    let noticeTimer;
    let hubConnection;
    let searchTimer;
    let progressTimer;

    const progressPercent = computed(() => {
      if (!currentImport.value || !currentImport.value.totalRows) return 0;
      return Math.round(currentImport.value.processedRows / currentImport.value.totalRows * 100);
    });

    function showNotice(message, type = "info") {
      notice.value = message;
      noticeType.value = type;
      clearTimeout(noticeTimer);
      noticeTimer = setTimeout(() => { notice.value = ""; }, 6000);
    }

    async function api(url, options = {}) {
      const response = await fetch(url, options);
      if (!response.ok) {
        let message = `Ошибка HTTP ${response.status}`;
        try {
          const body = await response.json();
          message = body.error || body.detail || message;
        } catch {
          message = response.statusText || message;
        }
        throw new Error(message);
      }
      if (response.status === 204) return null;
      return response.json();
    }

    function queryString(values) {
      const params = new URLSearchParams();
      Object.entries(values).forEach(([key, value]) => {
        if (value !== "" && value !== null && value !== undefined) params.set(key, value);
      });
      return params.toString();
    }

    async function loadProducts() {
      clearTimeout(searchTimer);
      searchTimer = setTimeout(async () => {
        try {
          const query = queryString({ search: search.value, category: category.value, brand: brand.value });
          const result = await api(`/api/products?${query}`);
          products.value = result.items;
          total.value = result.total;
        } catch (error) {
          showNotice(error.message, "error");
        }
      }, 180);
    }

    async function loadOptions() {
      try {
        Object.assign(options, await api("/api/catalog/options"));
      } catch (error) {
        showNotice(error.message, "error");
      }
    }

    async function loadImports() {
      try {
        imports.value = await api("/api/admin/imports");
      } catch (error) {
        showNotice(error.message, "error");
      }
    }

    async function refreshImport(id) {
      try {
        currentImport.value = await api(`/api/admin/imports/${id}`);
        importErrors.value = await api(`/api/admin/imports/${id}/errors`);
        return currentImport.value;
      } catch (error) {
        showNotice(error.message, "error");
        return null;
      }
    }

    function startProgressPolling(id) {
      clearInterval(progressTimer);
      progressTimer = setInterval(async () => {
        const job = await refreshImport(id);
        if (job && ["Completed", "Failed"].includes(job.status)) {
          clearInterval(progressTimer);
          loadImports();
          loadProducts();
        }
      }, 1500);
    }

    async function connectToImport(id) {
      if (!window.signalR) {
        startProgressPolling(id);
        return;
      }
      try {
        if (!hubConnection) {
          hubConnection = new HubConnectionBuilder()
            .withUrl("/hubs/imports")
            .withAutomaticReconnect()
            .build();
          hubConnection.on("ImportProgress", progress => {
            currentImport.value = { ...progress, id: progress.jobId };
            if (["Completed", "Failed"].includes(progress.status)) {
              clearInterval(progressTimer);
              refreshImport(progress.jobId);
              loadImports();
              loadProducts();
            }
          });
          hubConnection.onreconnected(() => {
            if (currentImport.value?.id) {
              hubConnection.invoke("JoinImport", currentImport.value.id)
                .catch(error => showNotice(`SignalR: ${error.message}`, "error"));
            }
          });
        }
        if (hubConnection.state === HubConnectionState.Disconnected) await hubConnection.start();
        await hubConnection.invoke("JoinImport", id);
        await refreshImport(id);
      } catch (error) {
        showNotice(`SignalR: ${error.message}`, "error");
        startProgressPolling(id);
      }
    }

    async function uploadWorkbook() {
      const file = uploadFile.value?.files?.[0];
      if (!file) return;
      busy.value = true;
      try {
        const form = new FormData();
        form.append("file", file);
        const result = await api("/api/admin/imports", { method: "POST", body: form });
        currentImport.value = { id: result.id, status: result.status, totalRows: 0, processedRows: 0, acceptedRows: 0, rejectedRows: 0 };
        importErrors.value = [];
        await connectToImport(result.id);
        showNotice("Файл принят в очередь. Прогресс будет обновляться автоматически.", "success");
        loadImports();
      } catch (error) {
        showNotice(error.message, "error");
      } finally {
        busy.value = false;
        if (uploadFile.value) uploadFile.value.value = "";
      }
    }

    async function loadAccess() {
      try {
        [bindings.value, currentIp.value] = await Promise.all([
          api("/api/admin/access"),
          api("/api/admin/access/me").then(result => result.ipAddress)
        ]);
      } catch (error) {
        showNotice(error.message, "error");
      }
    }

    async function addAccess() {
      try {
        await api("/api/admin/access", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify(accessForm)
        });
        accessForm.ipAddress = "";
        accessForm.device = "";
        accessForm.comment = "";
        await loadAccess();
        showNotice("IP-привязка сохранена.", "success");
      } catch (error) {
        showNotice(error.message, "error");
      }
    }

    async function deleteAccess(binding) {
      if (!window.confirm(`Удалить доступ для ${binding.ipAddress}?`)) return;
      try {
        await api(`/api/admin/access/${binding.id}`, { method: "DELETE" });
        await loadAccess();
        showNotice("IP-привязка удалена.", "success");
      } catch (error) {
        showNotice(error.message, "error");
      }
    }

    async function loadAudit() {
      try {
        auditEntries.value = await api(`/api/admin/audit?${queryString(auditFilter)}`);
      } catch (error) {
        showNotice(error.message, "error");
      }
    }

    function openImports() { tab.value = "imports"; loadImports(); }
    function openAccess() { tab.value = "access"; loadAccess(); }
    function openAudit() { tab.value = "audit"; loadAudit(); }
    function money(value) { return new Intl.NumberFormat("ru-RU", { style: "currency", currency: "RUB", maximumFractionDigits: 0 }).format(value); }
    function date(value) { return value ? new Date(value).toLocaleString("ru-RU") : "—"; }
    function prettyJson(value) {
      try { return JSON.stringify(JSON.parse(value), null, 2); }
      catch { return value; }
    }
    function prettyCharacteristics(product) {
      if (!product.characteristics?.length) return prettyJson(product.characteristicsJson);
      return JSON.stringify(Object.fromEntries(
        (product.characteristics || []).map(({ key, value }) => [key, value])
      ), null, 2);
    }
    function statusText(value) {
      return ({ Queued: "В очереди", Processing: "Обрабатывается", Completed: "Завершён", Failed: "Ошибка" })[value] || value;
    }
    function editProduct(product) {
      editing.value = { ...product, characteristicsJson: JSON.stringify(JSON.parse(product.characteristicsJson), null, 2) };
    }
    async function saveProduct() {
      try {
        const item = editing.value;
        const characteristics = JSON.parse(item.characteristicsJson);
        if (!characteristics || Array.isArray(characteristics) || typeof characteristics !== "object") {
          throw new Error("Характеристики должны быть JSON-объектом.");
        }
        await api(`/api/admin/products/${item.id}`, {
          method: "PUT",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ ...item, characteristics })
        });
        editing.value = null;
        await loadProducts();
        showNotice("Карточка товара обновлена.", "success");
      } catch (error) {
        showNotice(error.message, "error");
      }
    }

    onMounted(async () => {
      try {
        await api("/api/admin/access/me");
        isAdmin.value = true;
      } catch {
        isAdmin.value = false;
      }
      await Promise.all([loadProducts(), loadOptions()]);
    });

    return {
      tab, isAdmin, notice, noticeType, busy, products, total, options, search, category, brand,
      imports, currentImport, importErrors, bindings, currentIp, auditEntries, uploadFile, editing,
      accessForm, auditFilter, progressPercent, loadProducts, loadImports, refreshImport, uploadWorkbook,
      loadAccess, addAccess, deleteAccess, loadAudit, openImports, openAccess, openAudit,
      money, date, prettyJson, prettyCharacteristics, statusText, editProduct, saveProduct
    };
  }
}).mount("#app");
