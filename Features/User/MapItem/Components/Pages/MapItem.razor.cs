using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using STTproject.Data;
using STTproject.Features.User.MapItem.Components.Sections;
using STTproject.Features.User.MapItem.DTOs;
using STTproject.Features.User.MapItem.Services;
using STTproject.Features.User.MapItem.Validators;
using STTproject.Models;
using STTproject.Services;
using STTproject.Services.Diagnostics;
using STTproject.Shared.Components.Forms;
using STTproject.Shared.Helper;
using PricingStructure = STTproject.Features.Admin.PriceIncrease.DTOs.PricingStructure;
using PricingStructureResolver = STTproject.Features.Admin.PriceIncrease.DTOs.PricingStructureResolver;
using PriceListTypes = STTproject.Features.Admin.Subdistributor.DTOs.PriceListTypes;


namespace STTproject.Features.User.MapItem.Components.Pages
{
    public partial class MapItem
    {
        private bool showImportMapItemModal = false;

        private async Task HandleImportMapItemCompletedAsync()
        {
            showImportMapItemModal = false;
            selectedPrincipal = null;
            selectedCompanyItemIdForFilter = null;
            await LoadMapTablesAsync();
        }
        private HashSet<string> inUseUomNames = new(StringComparer.OrdinalIgnoreCase);
        private string BaseUomName => "Piece";
        private bool isPageLoading = true;
        private bool isDownloadingTemplate = false;
        private bool showAddUomModal = false;
        private string? modalCompanyItemCode;
        private string? modalCompanyItemName;
        private int? selectedCompanyItemId;
        private string? selectedPrincipal;
        private string? itemCode;
        private string? itemName;
        private string? modalStockUomName;
        private decimal? modalApplicableStockPrice;
        private string? modalPriceListLabel;
        private string? modalReferenceNote;

        // Finds the company stock UOM among the item's units (built-in spellings + this subd's UOM synonyms). Cached per subd.
        private UomNameMatcher uomMatcher = UomNameMatcher.BuiltInOnly;
        private int uomMatcherSubdId;

        private async Task<UomNameMatcher> GetUomMatcherAsync()
        {
            if (selectedSubdId == 0) return UomNameMatcher.BuiltInOnly;
            if (uomMatcherSubdId != selectedSubdId)
            {
                try
                {
                    uomMatcher = await mapItemService.GetUomNameMatcherAsync(selectedSubdId);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"UOM synonyms failed to load: {ex.GetBaseException().Message}");
                    uomMatcher = UomNameMatcher.BuiltInOnly;
                }
                uomMatcherSubdId = selectedSubdId;
            }
            return uomMatcher;
        }

        private string? SelectedCompanyStockUomName =>
            selectedCompanyItemId is int id ? companyItemsForDropdown.FirstOrDefault(i => i.CompanyItemId == id)?.StockUomName : null;

        /// <summary>Marks the entry that is the company stock UOM (page marker only, not saved).</summary>
        private void MarkStockEntries(UomNameMatcher matcher)
        {
            var stock = SelectedCompanyStockUomName;
            foreach (var (name, e) in uomEntries)
                e.IsStockUom = e.IsActive && e.Conversion == 1m && matcher.IsStockUom(selectedSubdId, name, stock);   // a stock-named bundle (B1T1, 2) isn't the stock UOM
        }

        private (decimal? Price, string? List, string? Note) ResolveStockReference(CompanyItemDropdownItem? ci)
        {
            if (ci is null) return (null, null, null);
            if (string.IsNullOrWhiteSpace(ci.StockUomName)) return (null, null, null);
            var list = subdList.FirstOrDefault(s => s.SubDistributorId == selectedSubdId)?.PriceListType;
            var structure = PricingStructureResolver.Resolve(ci.StockPrice, ci.StockPriceRegional, ci.StockPriceNational);

            return structure switch
            {
                PricingStructure.Dual when list == PriceListTypes.Regional => (ci.StockPriceRegional, "Regional", null),
                PricingStructure.Dual when list == PriceListTypes.National => (ci.StockPriceNational, "National", null),
                PricingStructure.Dual => (null, null,
                    "This item has Regional and National prices, but this sub-distributor has no price list. " +
                    "It won't receive price changes until one is assigned in Sub-Distributors admin."),
                PricingStructure.Single => (ci.StockPrice, null, null),
                PricingStructure.Invalid => (null, null,
                    "This company item has only one of its Regional/National prices. Ask an admin to complete it."),
                _ => (null, null, "This company item has no stock price configured yet.")
            };
        }
        private IJSObjectReference? jsModule;
        private string? suggestedUomName;
        private bool deepLinkApplied;
        private IJSObjectReference? mapItemJsModule;
        private DotNetObjectReference<MapItem>? objRef;
        private bool principalEnterPrimed = false;
        private List<string> availableUoms = new();
        private Dictionary<string, UomEntry> uomEntries = new();
        private Dictionary<string, string> validationErrors = new();
        private int? editingSubdItemId;
        private bool showConfirmModal = false;
        private string modalTitle = string.Empty;
        private string modalMessage = string.Empty;
        private ConfirmActionKind pendingConfirmAction = ConfirmActionKind.None;
        private MapSubDistributorItemRow? pendingItem;
        private string? itemActionErrorMessage;
        private string? confirmedCompanyItemSummary;
        private bool showErrorModal = false;
        private bool showDownloadTemplateModal = false;
        private bool showClearConfirmModal = false;
        private ImportMapItemResult? lastImportResult;
        private bool shouldHydrateClientStateAfterRender = false;
        private bool hasHydratedClientState = false;
        [Parameter] public bool IsAdminMode { get; set; }
        [Parameter] public EventCallback OnDraftChanged { get; set; }

        private async Task HandleDownloadTemplateSubmit((int SubdistributorId, string? Principal) filters)
        {
            showDownloadTemplateModal = false;
            try
            {
                isDownloadingTemplate = true;
                await InvokeAsync(StateHasChanged);
                await Task.Yield();
                var templateData = await mapItemService.GetTemplateDataAsync(filters.SubdistributorId, filters.Principal);
                await downloadTemplateService.GenerateAndDownloadExcelAsync(templateData);
            }
            catch (Exception ex)
            {
                var baseMsg = ex.GetBaseException()?.Message ?? ex.Message;

                itemActionErrorMessage = $"Failed to generate template: {baseMsg} Please try again or contact support.";
                showErrorModal = true;
            }
            finally
            {
                isDownloadingTemplate = false;
                await InvokeAsync(StateHasChanged);
            }
        }

        private Task HandleDownloadTemplateCancel()
        {
            showDownloadTemplateModal = false;
            return Task.CompletedTask;
        }

        private async Task OpenAddUomModal()
        {
            if (selectedCompanyItemId.HasValue)
            {
                var ci = companyItemsForDropdown.FirstOrDefault(i => i.CompanyItemId == selectedCompanyItemId.Value);
                modalCompanyItemCode = ci?.ItemCode;
                modalCompanyItemName = ci?.ItemName;
                modalStockUomName = ci?.StockUomName;
                (modalApplicableStockPrice, modalPriceListLabel, modalReferenceNote) = ResolveStockReference(ci);
                await GetUomMatcherAsync();
            }
            else
            {
                modalCompanyItemCode = null;
                modalCompanyItemName = null;
                modalStockUomName = null;
                modalApplicableStockPrice = null;
                modalPriceListLabel = null;
                modalReferenceNote = null;
            }

            if (editingSubdItemId.HasValue)
            {
                var usedNames = await mapItemService.GetInvoiceUsedUomNamesAsync(editingSubdItemId.Value);
                inUseUomNames = usedNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
            else
            {
                inUseUomNames = new(StringComparer.OrdinalIgnoreCase);
            }

            showAddUomModal = true;
            _ = PersistDraftAsync();
        }

        private Task CloseAddUomModalAsync()
        {
            showAddUomModal = false;
            suggestedUomName = null;
            _ = PersistDraftAsync();
            return Task.CompletedTask;
        }

        private async Task HandleAddUomModalAddAsync(Dictionary<string, UomEntry> updatedUomEntries)
        {
            uomEntries = updatedUomEntries
                .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.OrdinalIgnoreCase);

            availableUoms = uomEntries
                .Keys
                .OrderBy(uom => uom)
                .ToList();

            showAddUomModal = false;
            suggestedUomName = null;
            await PersistDraftAsync();
            StateHasChanged();
        }

        private string GetDraftStorageKey()
        {
            var userId = userContext.UserId ?? 0;
            return $"mapitem-draft:{userId}";
        }

        private string GetAddUomDraftStorageKey()
        {
            var userId = userContext.UserId ?? 0;
            var companyItemId = selectedCompanyItemId ?? 0;
            var subdItemKey = editingSubdItemId ?? 0;
            return $"mapitem-add-uom-draft:{userId}:{selectedSubdId}:{companyItemId}:{subdItemKey}";
        }
        private string GetLastSelectedSubdStorageKey()
        {
            var userId = userContext.UserId ?? 0;
            return $"mapitem-last-selected-subd:{userId}";
        }

        private readonly SemaphoreSlim mapTablesLoadLock = new(1, 1);
        private readonly SemaphoreSlim onParametersSetLock = new(1, 1);
        private List<SubDistributor> subdList = new();
        private AutoComplete<SubDistributor>? subdAutoComplete;

        /// <summary>Text shown and searched in the sub distributor picker: code and full name.</summary>
        private static string SubdText(SubDistributor s) =>
            string.IsNullOrWhiteSpace(s.SubdCode) ? s.SubdName : $"{s.SubdCode} - {s.SubdName}";

        private async Task OnSubdPickedAsync(string? value)
        {
            var id = int.TryParse(value, out var parsed) ? parsed : 0;
            if (id == selectedSubdId) return;

            selectedSubdId = id;
            await OnSubdChangedAsync();
        }

        private async Task FocusItemCodeAsync()
        {
            if (selectedSubdId == 0) return;
            await Task.Delay(10);
            if (mapItemInputHeader is not null) await mapItemInputHeader.FocusItemCodeAsync();
        }
        private int selectedSubdId;
        private string locationText = "---";
        private List<string> principals = new();
        private string? selectedDropdownPrincipal;
        private string? selectedCompanyItemDisplayName;
        private string selectedCompanyItemsFilterString = "All";
        private string selectedCompanyItemsPPGString = "All";
        private CompanyItemFilterMode selectedCompanyItemsFilter = CompanyItemFilterMode.All;
        private List<MapCompanyItemViewRow> companyItemsAll = new();
        private List<MapCompanyItemViewRow> companyItems = new();
        private List<MapSubDistributorItemRow> subDistributorItems = new();
        private List<MapSubDistributorItemRow> filteredSubDistributorItems = new();
        private List<CompanyItemDropdownItem> companyItemsForDropdown = new();
        private int? selectedCompanyItemIdForFilter = null;
        private MapItemInputHeader? mapItemInputHeader;

        private enum ConfirmActionKind
        {
            None,
            Add,
            Update
        }

        private bool IsSubDistributorSelected => selectedSubdId != 0;
        private bool IsEditingItem => editingSubdItemId.HasValue;

        private IEnumerable<CompanyItemDropdownItem> FilteredCompanyItemsForDropdown =>
            string.IsNullOrWhiteSpace(selectedDropdownPrincipal)
                ? companyItemsForDropdown
                : companyItemsForDropdown.Where(i => i.Principal == selectedDropdownPrincipal);

        private IEnumerable<string> CompanyItemPPG =>
            companyItemsAll
                .Select(item => item.PPG)
                .Where(PPG => !string.IsNullOrWhiteSpace(PPG))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(PPG => PPG);

        private IEnumerable<string> PrincipalsDropdown =>
            companyItemsForDropdown
                .Select(i => i.Principal)
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct()
                .OrderBy(p => p);

        private IEnumerable<string> DisplayPrincipalsDropdown =>
            string.IsNullOrWhiteSpace(selectedDropdownPrincipal) || PrincipalsDropdown.Contains(selectedDropdownPrincipal)
                ? PrincipalsDropdown
                : PrincipalsDropdown.Append(selectedDropdownPrincipal).OrderBy(p => p);

        private void OnPrincipalChanged()
        {
            if (selectedCompanyItemId.HasValue && !string.IsNullOrWhiteSpace(selectedDropdownPrincipal))
            {
                var currentSelectedItem = companyItemsForDropdown.FirstOrDefault(i => i.CompanyItemId == selectedCompanyItemId.Value);
                if (currentSelectedItem != null && currentSelectedItem.Principal != selectedDropdownPrincipal)
                {
                    ClearCompanyItemSelection();
                }
            }

            _ = PersistDraftAsync();
        }

        private Task ClearCompanyItemFilterAsync()
        {
            selectedCompanyItemIdForFilter = null;
            UpdateFilteredSubDistributorItems();
            return Task.CompletedTask;
        }

        private string? GetFieldError(string key)
            => validationErrors.TryGetValue(key, out var message) ? message : null;

        private void SetFieldError(string key, string message)
            => validationErrors[key] = message;

        private void ClearFieldError(string key)
            => validationErrors.Remove(key);

        private void ClearValidationErrors()
            => validationErrors.Clear();

        private void ClearItemActionError()
            => itemActionErrorMessage = null;

        private void ResetItemForm(bool persistDraft = true)
        {
            editingSubdItemId = null;
            itemCode = string.Empty;
            itemName = string.Empty;
            selectedCompanyItemId = null;
            selectedDropdownPrincipal = null;
            selectedCompanyItemDisplayName = null;
            availableUoms.Clear();
            uomEntries.Clear();
            ClearValidationErrors();
            ClearItemActionError();

            if (persistDraft)
            {
                _ = PersistDraftAsync();
            }
        }

        private void GoBackToHome()
        {
            Navigation.NavigateTo("/home", forceLoad: true);
        }

        async ValueTask IAsyncDisposable.DisposeAsync()
        {
            visit?.Dispose();
            if (mapItemJsModule is not null)
            {
                try
                {
                    await mapItemJsModule.InvokeVoidAsync("unregisterMapItemKeyHandler");
                    await mapItemJsModule.DisposeAsync();
                }
                catch
                {
                    // Best effort
                }
            }

            objRef?.Dispose();
        }

        [JSInvokable]
        public Task EscapeActionFromShortcut()
        {
            if (showAddUomModal)
            {
                showAddUomModal = false;
                StateHasChanged();
                return Task.CompletedTask;
            }

            if (showConfirmModal)
            {
                showConfirmModal = false;
                StateHasChanged();
                return Task.CompletedTask;
            }

            if (showClearConfirmModal)
            {
                showClearConfirmModal = false;
                StateHasChanged();
                return Task.CompletedTask;
            }

            if (showErrorModal)
            {
                showErrorModal = false;
                StateHasChanged();
                return Task.CompletedTask;
            }

            if (showDownloadTemplateModal)
            {
                showDownloadTemplateModal = false;
                StateHasChanged();
                return Task.CompletedTask;
            }

            if (showImportMapItemModal)
            {
                showImportMapItemModal = false;
                StateHasChanged();
                return Task.CompletedTask;
            }

            GoBackToHome();
            return Task.CompletedTask;
        }

        private bool IsAnyModalOpen =>
            showAddUomModal ||
            showConfirmModal ||
            showClearConfirmModal ||
            showErrorModal ||
            showDownloadTemplateModal ||
            showImportMapItemModal;

        [Inject] private PageMetrics Metrics { get; set; } = default!;

        // Performance measurement for this page visit.
        private PageVisit? visit;

        protected override void OnInitialized() => visit = Metrics.StartVisit("MapItem");

        protected override async Task OnParametersSetAsync()
        {
            using var _ = visit?.Measure("MapItem.OnParametersSet");
            // Use semaphore to ensure only one OnParametersSetAsync execution at a time
            // This prevents concurrent DbContext access when parameters change rapidly
            if (!await onParametersSetLock.WaitAsync(0))
            {
                // Another execution is already in progress, skip this one
                return;
            }

            try
            {
                await _OnParametersSetAsyncInternal();
            }
            finally
            {
                onParametersSetLock.Release();
            }
        }

        private async Task _OnParametersSetAsyncInternal()
        {
            if (!userContext.UserId.HasValue)
            {
                subdList = new();
                selectedSubdId = 0;
                locationText = "---";
                principals = new();
                selectedPrincipal = null;
                selectedCompanyItemsFilterString = "All";
                selectedCompanyItemsPPGString = "All";
                selectedCompanyItemsFilter = CompanyItemFilterMode.All;
                companyItemsAll = new();
                companyItems = new();
                subDistributorItems = new();
                ResetItemForm();
                return;
            }

            subdList = IsAdminMode
                ? await homeService.GetAllSubDistributorsAsync()
                : await homeService.GetSubDistributorsAsync(userContext.UserId.Value);
            shouldHydrateClientStateAfterRender = true;

            if (selectedSubdId == 0)
            {
                if (!IsAdminMode && hasHydratedClientState)
                {
                    await RestoreLastSelectedSubdAsync();
                }
            }

            if (!subdList.Any())
            {
                selectedSubdId = 0;
                locationText = "---";
                principals = new();
                selectedPrincipal = null;
                selectedCompanyItemsFilterString = "All";
                selectedCompanyItemsPPGString = "All";
                selectedCompanyItemsFilter = CompanyItemFilterMode.All;
                companyItemsAll = new();
                companyItems = new();
                subDistributorItems = new();
                ResetItemForm();
                return;
            }

            if (selectedSubdId != 0 && !subdList.Any(s => s.SubDistributorId == selectedSubdId))
            {
                selectedSubdId = 0;
                selectedCompanyItemsFilterString = "All";
                selectedCompanyItemsPPGString = "All";
                selectedCompanyItemsFilter = CompanyItemFilterMode.All;
                ResetItemForm();
            }

            UpdateSelectedSubdLocation();
            await LoadMapTablesAsync();

            if (hasHydratedClientState && selectedSubdId != 0)
            {
                await RestoreDraftStateOnlyAsync();
            }
        }

        protected override async Task OnAfterRenderAsync(bool firstRender)
        {
            if (firstRender)
            {
                visit?.Mark("first interactive render");
                using var _ = visit?.Measure("MapItem.FirstRender");
                jsModule ??= await JS.InvokeAsync<IJSObjectReference>("import", "/js/salesinvoice.js");
                objRef = DotNetObjectReference.Create(this);
                try
                {
                    mapItemJsModule = await JS.InvokeAsync<IJSObjectReference>("import", "/js/mapitem.js");
                    await mapItemJsModule.InvokeVoidAsync("registerMapItemKeyHandler", objRef);
                }
                catch (TaskCanceledException) { isPageLoading = false; return; }
                catch (JSDisconnectedException) { isPageLoading = false; return; }
                catch (JSException) { isPageLoading = false; return; }

                if (subdAutoComplete is not null) await subdAutoComplete.GetInputRef().FocusAsync();

                if (shouldHydrateClientStateAfterRender && !hasHydratedClientState && userContext.UserId.HasValue)
                {
                    await HydrateClientStateAfterRenderAsync();
                }

                await ApplyDeepLinkAsync();

                isPageLoading = false;
                StateHasChanged();
            }
        }

        /// <summary>
        /// Opened from an import error as /admin/mapitem?subd=&amp;sku=&amp;uom=. Loads that subdistributor, opens the mapped item with that
        /// SKU for editing and opens the Add UOM window with the unit entered. Runs once, after the saved draft has been restored, so the
        /// link wins over an old draft. Anything it cannot find is reported and the page is left as far as it got.
        /// </summary>
        private async Task ApplyDeepLinkAsync()
        {
            if (deepLinkApplied || !IsAdminMode || !userContext.UserId.HasValue) return;
            deepLinkApplied = true;

            // The first render happens while OnParametersSetAsync is still loading the sub distributors, so wait for it to finish.
            await onParametersSetLock.WaitAsync();
            onParametersSetLock.Release();

            var query = System.Web.HttpUtility.ParseQueryString(new Uri(Navigation.Uri).Query);

            // Opened from a company item as /admin/mapitem?companyitem=ID (optionally with &subd=): show only the
            // sub-distributor items mapped to it. Without a subd, admin mode lists every sub-distributor's items.
            int? linkCompanyItemId = int.TryParse(query["companyitem"], out var ciId) && ciId > 0 ? ciId : null;

            if (!int.TryParse(query["subd"], out var subdId) || subdId <= 0)
            {
                if (linkCompanyItemId is int onlyItem)
                {
                    selectedSubdId = 0;
                    UpdateSelectedSubdLocation();
                    selectedPrincipal = null;
                    ResetItemForm(persistDraft: false);
                    await LoadMapTablesAsync();
                    ApplyCompanyItemLinkFilter(onlyItem);
                }
                return;
            }
            var sku = query["sku"]?.Trim();
            var skuName = query["name"]?.Trim();
            var uom = query["uom"]?.Trim();

            if (!subdList.Any(s => s.SubDistributorId == subdId))
            {
                itemActionErrorMessage = "The sub distributor from the import error was not found.";
                showErrorModal = true;
                return;
            }

            selectedSubdId = subdId;
            UpdateSelectedSubdLocation();
            selectedPrincipal = null;
            ResetItemForm(persistDraft: false);
            await LoadMapTablesAsync();

            if (linkCompanyItemId is int linkedItem)
            {
                ApplyCompanyItemLinkFilter(linkedItem);
                return;
            }

            // Item not found: nothing is mapped yet, so put the code and name from the file into the header and let the admin pick the company item.
            var newSku = query["newsku"]?.Trim();
            var newName = query["newname"]?.Trim();
            if (!string.IsNullOrWhiteSpace(newSku) || !string.IsNullOrWhiteSpace(newName))
            {
                itemCode = newSku ?? string.Empty;
                itemName = newName ?? string.Empty;
                await PersistDraftAsync();
                StateHasChanged();
                return;
            }

            if (string.IsNullOrWhiteSpace(sku) && string.IsNullOrWhiteSpace(skuName)) return;

            // LoadMapTablesAsync above already loaded this sub distributor's items. Find the one the file meant by its
            // sub item code AND item name. If the name differs slightly, fall back to the code alone, then the name alone,
            // but only when that picks exactly one item. It never guesses between several.
            static string Norm(string? v) => string.Join(' ', (v ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
            var wantCode = Norm(sku);
            var wantName = Norm(skuName);
            var forSubd = subDistributorItems.ToList();

            MapSubDistributorItemRow? item = null;
            if (wantCode.Length > 0 && wantName.Length > 0)
                item = forSubd.FirstOrDefault(i => Norm(i.SubItemCode) == wantCode && Norm(i.Description) == wantName);
            if (item is null && wantCode.Length > 0)
            {
                var byCode = forSubd.Where(i => Norm(i.SubItemCode) == wantCode).ToList();
                if (byCode.Count == 1) item = byCode[0];
            }
            if (item is null && wantName.Length > 0)
            {
                var byName = forSubd.Where(i => Norm(i.Description) == wantName).ToList();
                if (byName.Count == 1) item = byName[0];
            }

            if (item is null)
            {
                var what = string.IsNullOrWhiteSpace(skuName) ? $"SKU '{sku}'" : $"SKU '{sku}' / '{skuName}'";
                itemActionErrorMessage = $"No single mapped item matching {what} was found for this sub distributor. Map the item first, then fix its units.";
                showErrorModal = true;
                return;
            }

            await BeginEditItem(item);
            if (!string.IsNullOrWhiteSpace(uom)) suggestedUomName = uom;
            await OpenAddUomModal();
            StateHasChanged();
        }

        /// <summary>Filters the sub-distributor items to one company item, the same as clicking its row in the company items table.</summary>
        private void ApplyCompanyItemLinkFilter(int companyItemId)
        {
            var row = companyItemsAll.FirstOrDefault(c => c.CompanyItemId == companyItemId);
            selectedCompanyItemIdForFilter = companyItemId;
            selectedPrincipal = string.IsNullOrWhiteSpace(row?.Principal) ? null : row!.Principal;
            UpdateFilteredSubDistributorItems();

            if (!filteredSubDistributorItems.Any())
            {
                itemActionErrorMessage = selectedSubdId == 0
                    ? "No sub-distributor items are mapped to this company item yet."
                    : "This sub-distributor has no items mapped to this company item.";
                showErrorModal = true;
            }
        }

        private async Task HydrateClientStateAfterRenderAsync()
        {
            if (hasHydratedClientState)
            {
                return;
            }

            hasHydratedClientState = true;

            if (selectedSubdId == 0)
            {
                if (!IsAdminMode)
                {
                    await RestoreLastSelectedSubdAsync();
                }
            }

            if (selectedSubdId != 0)
            {
                UpdateSelectedSubdLocation();
                await LoadMapTablesAsync();
                await RestoreDraftStateOnlyAsync();
            }
            else
            {
                await LoadMapTablesAsync();
                await RestoreDraftStateOnlyAsync();
            }
        }

        private async Task HandleSubdKeyDown(KeyboardEventArgs e)
        {
            // Enter is handled by the picker (OnConfirmed); Tab moves on to the item code.
            if (e.Key == "Tab" && !e.ShiftKey)
            {
                await FocusItemCodeAsync();
            }
        }

        private async Task HandleItemCodeKeyDown(KeyboardEventArgs e)
        {
            if (e.Key != "Enter" && e.Key != "Tab")
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(itemCode))
            {
                SetFieldError(MapItemValidation.Form.SkuCode.Key, MapItemValidation.Form.SkuCode.ErrorMessage);
                return;
            }

            ClearFieldError(MapItemValidation.Form.SkuCode.Key);
            await Task.Delay(10);
            if (mapItemInputHeader is not null)
            {
                await mapItemInputHeader.FocusItemNameAsync();
            }
        }

        private async Task HandleItemNameKeyDown(KeyboardEventArgs e)
        {
            if (e.Key != "Enter" && e.Key != "Tab")
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(itemName))
            {
                SetFieldError(MapItemValidation.Form.ItemName.Key, MapItemValidation.Form.ItemName.ErrorMessage);
                return;
            }

            ClearFieldError(MapItemValidation.Form.ItemName.Key);
            await Task.Delay(10);
            if (mapItemInputHeader is not null)
            {
                await mapItemInputHeader.FocusPrincipalAsync();
            }
        }

        private async Task HandlePrincipalKeyDown(KeyboardEventArgs e)
        {
            if (e.Key == "Enter")
            {
                if (!principalEnterPrimed)
                {
                    principalEnterPrimed = true;
                    if (mapItemInputHeader is not null)
                    {
                        await mapItemInputHeader.OpenPrincipalDropdownAsync();
                    }
                    return;
                }

                principalEnterPrimed = false;
                await Task.Delay(10);
                if (mapItemInputHeader is not null)
                {
                    await mapItemInputHeader.FocusCompanyItemAsync();
                }
                return;
            }

            if (e.Key == "Tab" && !e.ShiftKey)
            {
                await Task.Delay(10);
                if (mapItemInputHeader is not null)
                {
                    await mapItemInputHeader.FocusCompanyItemAsync();
                }
            }
        }

        private async Task HandleDownloadErrorReport(List<ImportMapItemRowResult> filteredRows)
        {
            if (lastImportResult == null || filteredRows.Count == 0) return;

            var bytes = downloadTemplateService.GenerateErrorReportExcel(lastImportResult, filteredRows);
            var fileName = $"MapItem-Import-Errors-{DateTime.Now:yyyyMMdd-HHmmss}.xlsx";

            await JS.InvokeVoidAsync(
                "downloadFileFromBytes",
                fileName,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                Convert.ToBase64String(bytes));
        }

        private async Task OnSubdChangedAsync()
        {
            UpdateSelectedSubdLocation();
            await PersistLastSelectedSubdAsync();
            selectedPrincipal = null;
            ResetItemForm(persistDraft: false);
            // Load tables for the selected sub-distributor
            await LoadMapTablesAsync();
            // Then restore the draft state for this sub-distributor
            await RestoreDraftStateOnlyAsync();
        }

        private void UpdateSelectedSubdLocation()
        {
            var selected = subdList.FirstOrDefault(s => s.SubDistributorId == selectedSubdId);
            locationText = selected == null
                ? "---"
                : FormatHelper.FormatLocation(selected.CityMunicipality ?? "N/A", selected.Province ?? "N/A");
        }

        private async Task LoadMapTablesAsync()
        {
            // Acquire lock to ensure only one execution at a time, preventing DbContext threading issues
            await mapTablesLoadLock.WaitAsync();
            try
            {
                await _LoadMapTablesAsyncInternal();
            }
            finally
            {
                mapTablesLoadLock.Release();
            }
        }

        /// <summary>
        /// Internal method that performs the database load without lock acquisition.
        /// Only call this when you already hold the mapTablesLoadLock.
        /// </summary>
        private async Task _LoadMapTablesAsyncInternal()
        {
            if (!userContext.UserId.HasValue)
            {
                principals = new();
                companyItems = new();
                subDistributorItems = new();
                companyItemsForDropdown = new();
                return;
            }

            companyItemsForDropdown = await mapItemService.GetCompanyItemsForDropdownAsync(
                userContext.UserId.Value, selectedSubdId);

            companyItemsWithStockUom = companyItemsForDropdown
                .Where(i => !string.IsNullOrWhiteSpace(i.StockUomName))
                .Select(i => i.CompanyItemId)
                .ToHashSet();

            principals = await mapItemService.GetMapItemPrincipalsAsync(userContext.UserId.Value, selectedSubdId);
            var companyRows = await mapItemService.GetMapCompanyItemsAsync(
                userContext.UserId.Value,
                selectedSubdId,
                selectedPrincipal,
                IsSubDistributorSelected ? selectedCompanyItemsFilter : CompanyItemFilterMode.All);

            var shouldLoadSubDistributorItems = selectedSubdId != 0 || IsAdminMode;
            subDistributorItems = shouldLoadSubDistributorItems
                ? await mapItemService.GetMapSubDistributorItemsAsync(
                    userContext.UserId.Value,
                    selectedSubdId,
                    selectedPrincipal,
                    includeAllSubDistributors: IsAdminMode)
                : new List<MapSubDistributorItemRow>();

            // Always loaded: the item table lists them under "Inactive items" and shows their count.
            inactiveSubDistributorItems = shouldLoadSubDistributorItems
                ? await mapItemService.GetMapSubDistributorItemsAsync(
                    userContext.UserId.Value,
                    selectedSubdId,
                    selectedPrincipal,
                    includeAllSubDistributors: IsAdminMode,
                    inactiveOnly: true)
                : new List<MapSubDistributorItemRow>();

            companyItemsAll = companyRows
                .GroupBy(x => new { x.CompanyItemId, x.CompanyItemCode, x.Description, x.PPG })
                .Select(group => new MapCompanyItemViewRow
                {
                    CompanyItemId = group.Key.CompanyItemId,
                    CompanyItemCode = group.Key.CompanyItemCode,
                    Principal = group.Select(x => x.Principal).FirstOrDefault() ?? string.Empty,
                    ItemName = group.Key.Description,
                    PPG = group.Key.PPG,
                    EffectivityDate = group.Where(x => x.EffectivityDate.HasValue)
                        .Select(x => x.EffectivityDate)
                        .OrderByDescending(date => date)
                        .FirstOrDefault(),
                    PriceIncreaseAmount = group.Where(x => x.PriceIncreaseAmount.HasValue)
                        .Select(x => x.PriceIncreaseAmount)
                        .FirstOrDefault(),
                    RecentAppliedDate = group.Where(x => x.RecentAppliedDate.HasValue)
                        .Select(x => x.RecentAppliedDate)
                        .OrderByDescending(d => d)
                        .FirstOrDefault(),
                    UomName = string.Join(", ", group
                        .Where(x => !string.IsNullOrWhiteSpace(x.UomName))
                        .Select(x => $"{x.UomName} - {x.Price:N2}"))
                    ,
                    IsMapped = subDistributorItems.Any(s => s.CompanyItemId == group.Key.CompanyItemId)
                })
                .OrderBy(x => x.CompanyItemCode)
                .ToList();

            ApplyCompanyItemFilters();
            UpdateFilteredSubDistributorItems();
        }

        private async Task FilterByPrincipalAsync(string? principal)
        {
            selectedPrincipal = principal;
            selectedCompanyItemIdForFilter = null;
            await LoadMapTablesAsync();
        }

        private void OnCompanyItemRowClicked(MapCompanyItemViewRow item)
        {
            if (selectedCompanyItemIdForFilter == item.CompanyItemId)
            {
                selectedCompanyItemIdForFilter = null;
                selectedPrincipal = null;
            }
            else
            {
                selectedCompanyItemIdForFilter = item.CompanyItemId;
                selectedPrincipal = string.IsNullOrWhiteSpace(item.Principal) ? null : item.Principal;
            }
            UpdateFilteredSubDistributorItems();
        }

        private void UpdateFilteredSubDistributorItems()
        {
            if (selectedCompanyItemIdForFilter.HasValue)
            {
                filteredSubDistributorItems = subDistributorItems
                    .Where(item => item.CompanyItemId == selectedCompanyItemIdForFilter.Value)
                    .ToList();
            }
            else
            {
                filteredSubDistributorItems = subDistributorItems;
            }

            tableSubdItems = filteredSubDistributorItems
                .Concat(inactiveSubDistributorItems.Where(item =>
                    !selectedCompanyItemIdForFilter.HasValue || item.CompanyItemId == selectedCompanyItemIdForFilter.Value))
                .ToList();
        }

        private Task ValidateFormAsync()
        {
            return ValidateFormInternalAsync();
        }

        private async Task ValidateFormInternalAsync()
        {
            validationErrors = await MapItemValidation.ValidateFormAsync(
                editingSubdItemId,
                itemCode,
                itemName,
                selectedCompanyItemId,
                uomEntries.Any(),
                async () => await IsExactDuplicateMappingAsync());
        }

        private async Task<bool> IsExactDuplicateMappingAsync()
        {
            if (!IsSubDistributorSelected
                || string.IsNullOrWhiteSpace(itemCode)
                || string.IsNullOrWhiteSpace(itemName)
                || !selectedCompanyItemId.HasValue)
            {
                return false;
            }

            var candidates = subDistributorItems
                .Where(x => x.SubdItemId != (editingSubdItemId ?? 0))
                .Where(x => string.Equals(x.SubItemCode, itemCode, StringComparison.OrdinalIgnoreCase))
                .Where(x => string.Equals(x.Description, itemName, StringComparison.OrdinalIgnoreCase))
                .Where(x => x.CompanyItemId == selectedCompanyItemId.Value)
                .ToList();

            if (candidates.Count == 0)
            {
                return false;
            }

            foreach (var candidate in candidates)
            {
                var existingUoms = await mapItemService.GetSubdItemUomsAsync(candidate.SubdItemId);
                if (UomEntriesMatchExactly(existingUoms, uomEntries))
                {
                    return true;
                }
            }

            return false;
        }
        private bool SelectedCompanyItemRequiresStockUom =>
            selectedCompanyItemId.HasValue &&
            !string.IsNullOrWhiteSpace(
                companyItemsForDropdown.FirstOrDefault(i => i.CompanyItemId == selectedCompanyItemId.Value)?.StockUomName);
        private bool UomEntriesMatchExactly(IEnumerable<ItemsUom>? existingUoms, Dictionary<string, UomEntry> currentEntries)
        {
            var existingList = existingUoms?.ToList() ?? new List<ItemsUom>();

            var existingNormalized = existingList
                .ToDictionary(
                    u => NormalizeBaseUomName(u.UomName),
                    u => u.ConversionToBase,
                    StringComparer.OrdinalIgnoreCase);

            var currentNormalized = currentEntries
                .ToDictionary(
                    e => NormalizeBaseUomName(e.Key),
                    e => e.Value.Conversion,
                    StringComparer.OrdinalIgnoreCase);

            if (existingNormalized.Count != currentNormalized.Count)
            {
                return false;
            }
            foreach (var (uomName, existing) in existingNormalized)
            {
                if (!currentNormalized.TryGetValue(uomName, out var current))
                {
                    return false;
                }

                if (existing != current)
                {
                    return false;
                }
            }
            return true;
        }
        private Task HandleFormFieldBlur(FocusEventArgs _)
        {
            principalEnterPrimed = false;
            return ValidateFormAsync();
        }
        private HashSet<int> companyItemsWithStockUom = new();
        private async Task OnCompanyItemsFilterStringChanged()
        {
            if (Enum.TryParse<CompanyItemFilterMode>(selectedCompanyItemsFilterString, out var filterMode))
            {
                selectedCompanyItemsFilter = filterMode;
            }
            else
            {
                selectedCompanyItemsFilter = CompanyItemFilterMode.All;
                selectedCompanyItemsFilterString = "All";
            }

            selectedCompanyItemIdForFilter = null;
            await LoadMapTablesAsync();
            await PersistDraftAsync();
        }

        private Task OnCompanyItemsPPGChanged()
        {
            if (!selectedCompanyItemsPPGString.Equals("All", StringComparison.OrdinalIgnoreCase) &&
                !CompanyItemPPG.Contains(selectedCompanyItemsPPGString, StringComparer.OrdinalIgnoreCase))
            {
                selectedCompanyItemsPPGString = "All";
            }

            selectedCompanyItemIdForFilter = null;
            ApplyCompanyItemFilters();
            return PersistDraftAsync();
        }

        private async Task OnAutocompleteSelected(CompanyItemDropdownItem? item)
        {
            if (item != null)
            {
                await SelectCompanyItem(item.CompanyItemId);
                ClearFieldError(MapItemValidation.Form.CompanyItem.Key);
            }
            else
            {
                ClearCompanyItemSelection();
            }

            await ValidateFormAsync();
            await PersistDraftAsync();
        }

        private async Task OnCompanyItemConfirmed()
        {
            await Task.Delay(10);
            if (mapItemInputHeader is not null)
            {
                await mapItemInputHeader.FocusAddUomButtonAsync();
            }
        }

        private async Task HandleMapCompanyItemRequestedAsync(int companyItemId)
        {
            await SelectCompanyItem(companyItemId);
            if (mapItemInputHeader is not null)
            {
                await mapItemInputHeader.FocusCompanyItemAsync();
            }
        }

        private Task HandleItemCodeChanged()
        {
            return PersistDraftAsync();
        }

        private Task HandleItemNameChanged()
        {
            return PersistDraftAsync();
        }

        private Task OnCompanyItemValueChanged(string? value)
        {
            selectedCompanyItemDisplayName = value;
            return PersistDraftAsync();
        }

        private async Task SelectCompanyItem(int companyItemId)
        {
            await mapTablesLoadLock.WaitAsync();
            try
            {
                selectedCompanyItemId = companyItemId;
                var selectedItem = companyItemsForDropdown.FirstOrDefault(x => x.CompanyItemId == companyItemId);
                if (selectedItem != null)
                {
                    selectedDropdownPrincipal = selectedItem.Principal;
                    selectedCompanyItemDisplayName = selectedItem.ItemName;

                    if (editingSubdItemId.HasValue)
                    {
                        availableUoms = uomEntries.Keys.OrderBy(x => x).ToList();
                    }
                    else
                    {
                        availableUoms = await mapItemService.GetCompanyItemUomsAsync(companyItemId);

                        jsModule ??= await JS.InvokeAsync<IJSObjectReference>("import", "/js/salesinvoice.js");
                        var addDraftJson = await jsModule.InvokeAsync<string?>("loadSalesInvoiceDraft", GetAddUomDraftStorageKey());

                        if (string.IsNullOrWhiteSpace(addDraftJson) && !uomEntries.Any())
                        {
                            // Conversions are relative to the company stock UOM, so a new item starts with that unit at 1
                            // (a convenience: the item can drop it, the stock UOM is always 1 with or without a row).
                            var startName = string.IsNullOrWhiteSpace(selectedItem.StockUomName)
                                ? BaseUomName
                                : selectedItem.StockUomName.Trim();
                            uomEntries = new Dictionary<string, UomEntry>(StringComparer.OrdinalIgnoreCase)
                            {
                                [startName] = new UomEntry
                                {
                                    Conversion = 1m,
                                    IsActive = true,
                                    IsStockUom = !string.IsNullOrWhiteSpace(selectedItem.StockUomName)
                                }
                            };
                        }
                    }
                }

                ClearFieldError(MapItemValidation.Form.CompanyItem.Key);
                await PersistDraftAsync();
            }
            finally
            {
                mapTablesLoadLock.Release();
            }
        }

        private void ClearCompanyItemSelection()
        {
            selectedCompanyItemId = null;
            selectedDropdownPrincipal = null;
            selectedCompanyItemDisplayName = null;

            if (!IsEditingItem)
            {
                availableUoms = new();
                uomEntries = new();
            }

            ClearFieldError(MapItemValidation.Form.CompanyItem.Key);
            _ = PersistDraftAsync();
        }

        private string GetSelectedCompanyItemName()
        {
            if (!selectedCompanyItemId.HasValue)
            {
                return selectedCompanyItemDisplayName ?? string.Empty;
            }

            var item = companyItemsForDropdown.FirstOrDefault(i => i.CompanyItemId == selectedCompanyItemId.Value);
            return item?.ItemName ?? selectedCompanyItemDisplayName ?? string.Empty;
        }

        private string GetUnitOfMeasureSummary()
        {
            if (!uomEntries.Any())
            {
                return "No unit of measure added";
            }

            return string.Join(", ", uomEntries
                .Where(entry => entry.Value.IsActive)
                .OrderByDescending(entry => entry.Value.IsStockUom)
                .ThenByDescending(entry => entry.Value.Conversion)
                .Select(entry =>
                {
                    var conversionStr = entry.Value.Conversion is decimal c
                        ? $" ({Math.Round(c, 6).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture)})"
                        : " (no conversion)";
                    var stockStr = entry.Value.IsStockUom ? " [stock]" : "";
                    var priceStr = entry.Value.Price.HasValue ? $" - {entry.Value.Price.Value:N2}" : "";
                    return $"{entry.Key}{conversionStr}{stockStr}{priceStr}";
                }));
        }

        private async Task SaveItemAsync()
        {
            await ValidateFormAsync();

            if (validationErrors.Any() || !userContext.UserId.HasValue || !selectedCompanyItemId.HasValue)
            {
                return;
            }

            // The company stock UOM needn't be one of the units (it is always 1); every priced unit needs a conversion.
            var conversionMissing = SelectedCompanyItemRequiresStockUom
                && uomEntries.Any(x => x.Value.IsActive && x.Value.Conversion is not > 0);

            if (!uomEntries.Any() || conversionMissing)
            {
                modalTitle = IsEditingItem ? "Update Item" : "Add Item";
                modalMessage = string.Empty;
                pendingConfirmAction = IsEditingItem ? ConfirmActionKind.Update : ConfirmActionKind.Add;
                confirmedCompanyItemSummary = GetSelectedCompanyItemName();
                itemActionErrorMessage = uomEntries.Any()
                    ? "Every unit needs a conversion (relative to the company stock UOM). Open Add UOM to fix it."
                    : "At least one UOM must be added before saving this item.";
                showConfirmModal = true;
                await PersistDraftAsync();
                return;
            }

            modalTitle = IsEditingItem ? "Update Item" : "Add Item";
            modalMessage = IsEditingItem
                ? $"Do you want to update '{itemCode}'?"
                : $"Do you want to add '{itemCode}'?";
            pendingConfirmAction = IsEditingItem ? ConfirmActionKind.Update : ConfirmActionKind.Add;
            confirmedCompanyItemSummary = GetSelectedCompanyItemName();
            itemActionErrorMessage = null;
            showConfirmModal = true;
            await PersistDraftAsync();
        }

        private async Task PersistItemAsync()
        {
            await mapTablesLoadLock.WaitAsync();
            try
            {
                if (!userContext.UserId.HasValue || !selectedCompanyItemId.HasValue)
                {
                    return;
                }

                var units = string.Join(", ", uomEntries.Select(p => $"{p.Key} ({p.Value.Conversion})"));
                Console.WriteLine($"{(IsEditingItem ? "Updated" : "Added")}: CompanyItemId={selectedCompanyItemId}, Principal={selectedDropdownPrincipal}, SKU={itemCode}, ItemName={itemName}, Units={units}");

                var item = new SubdItem
                {
                    SubdItemId = editingSubdItemId ?? 0,
                    SubdItemCode = itemCode ?? string.Empty,
                    ItemName = itemName ?? string.Empty,
                    SubDistributorId = selectedSubdId,
                    CompanyItemId = selectedCompanyItemId.Value,
                    IsActive = true,
                    CreatedDate = DateTime.UtcNow,
                    CreatedBy = userContext.UserId.Value,
                    UpdatedBy = IsEditingItem ? userContext.UserId.Value : null,
                    UpdatedDate = IsEditingItem ? DateTime.UtcNow : null
                };

                if (IsEditingItem)
                {
                    var updateResult = await mapItemService.UpdateSubdItemAsync(item);
                    if (updateResult.IsUpdated)
                    {
                        try
                        {
                            var saved = await mapItemService.SaveSubdItemUomPricesAsync(editingSubdItemId ?? 0, uomEntries, userContext.UserId ?? 0, requireStockUom: SelectedCompanyItemRequiresStockUom);
                            if (!saved)
                            {
                                itemActionErrorMessage = "Unable to save UOM prices. Check that the UOMs and prices are valid and try again. If the problem persists, contact support.";
                                showErrorModal = true;
                                return;
                            }
                        }
                        catch (Exception ex)
                        {
                            itemActionErrorMessage = $"Unable to save UOM prices: {ex.GetBaseException().Message}";
                            showErrorModal = true;
                            return;
                        }

                        // Moves queued in the units window onto units that only now exist.
                        var moved = await RunPendingUomMovesAsync(editingSubdItemId ?? 0, uomEntries);

                        ResetItemForm();
                        await _LoadMapTablesAsyncInternal();
                        await ClearDraftAsync();

                        if (moved.Errors.Count > 0)
                        {
                            itemActionErrorMessage = "The item was saved, but some invoice lines weren't moved:\n"
                                + string.Join("\n", moved.Errors.Concat(moved.Done));
                            showErrorModal = true;
                        }
                        else if (moved.Done.Count > 0)
                        {
                            retireDoneMessage = "The item was saved. " + string.Join(" ", moved.Done);
                        }
                    }
                    else if (!string.IsNullOrWhiteSpace(updateResult.ErrorMessage))
                    {
                        itemActionErrorMessage = updateResult.ErrorMessage;
                        showErrorModal = true;
                    }

                    return;
                }

                // Plain insert path — same wrapping
                var success = await mapItemService.AddSubdItemAsync(item);

                if (success)
                {
                    if (item.SubdItemId > 0)
                    {
                        try
                        {
                            var saved = await mapItemService.SaveSubdItemUomPricesAsync(item.SubdItemId, uomEntries, userContext.UserId ?? 0, requireStockUom: SelectedCompanyItemRequiresStockUom);
                            if (!saved)
                            {
                                itemActionErrorMessage = "Unable to save UOM prices. Check that the UOMs and prices are valid and try again. If the problem persists, contact support.";
                                showErrorModal = true;
                                return;
                            }
                        }
                        catch (Exception ex)
                        {
                            itemActionErrorMessage = $"Unable to save UOM prices: {ex.GetBaseException().Message}";
                            showErrorModal = true;
                            return;
                        }
                    }

                    ResetItemForm();
                    await _LoadMapTablesAsyncInternal();
                    if (mapItemInputHeader is not null)
                    {
                        await mapItemInputHeader.FocusItemCodeAsync();
                    }
                    await ClearDraftAsync();
                }
            }
            finally
            {
                mapTablesLoadLock.Release();
            }
        }

        private async Task BeginEditItem(MapSubDistributorItemRow item)
        {
            editingSubdItemId = item.SubdItemId;
            itemCode = item.SubItemCode;
            itemName = item.Description;
            selectedCompanyItemId = item.CompanyItemId;
            selectedCompanyItemDisplayName = item.CompanyItemName;
            selectedDropdownPrincipal = item.Principal;

            // Inactive units too, so the Add UOM window can show them (dimmed, with Reactivate).
            var existingUoms = await mapItemService.GetSubdItemUomsAsync(item.SubdItemId, includeInactive: true);
            if (existingUoms is not null && existingUoms.Any())
            {
                availableUoms = existingUoms
                    .Select(u => (u.UomName ?? string.Empty).Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(u => u)
                    .ToList();

                uomEntries = new Dictionary<string, UomEntry>(StringComparer.OrdinalIgnoreCase);
                foreach (var name in availableUoms)
                {
                    // If a name has an active and an inactive row, the active one wins.
                    var matched = existingUoms
                        .Where(e => string.Equals((e.UomName ?? string.Empty).Trim(), name, StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(e => e.IsActive)
                        .FirstOrDefault();

                    if (matched != null)
                    {
                        uomEntries[name] = new UomEntry
                        {
                            ItemsUomId = matched.ItemsUomId,
                            // Older saves can hold 0.9999996 for 1 (12 × 0.0833333): snap so the stock UOM is recognised.
                            Conversion = matched.ConversionToBase is decimal c && c > 0
                                ? STTproject.Features.User.MapItem.Components.Modals.AddUom.SnapConversion(c)
                                : matched.ConversionToBase,
                            IsActive = matched.IsActive
                        };
                    }
                }

                MarkStockEntries(await GetUomMatcherAsync());
            }
            else
            {
                availableUoms = new List<string>();
                uomEntries = new Dictionary<string, UomEntry>(StringComparer.OrdinalIgnoreCase);
            }

            ClearValidationErrors();
            await PersistDraftAsync();
        }

        // ── Retiring an item / unit that saved invoices use ──────────────

        private int? retireItemId;
        private MapSubDistributorItemRow? retireItemRow;
        private string? retireDoneMessage;
        private List<MapSubDistributorItemRow> inactiveSubDistributorItems = new();
        /// <summary>What the item table shows: the filtered active items, then (when shown) the inactive ones.</summary>
        private List<MapSubDistributorItemRow> tableSubdItems = new();

        /// <summary>
        /// Runs the moves queued on units (their lines go to a unit that was new until this save), each all or nothing.
        /// A move that can't run leaves its unit as it was and says why.
        /// </summary>
        private async Task<(List<string> Done, List<string> Errors)> RunPendingUomMovesAsync(
            int subdItemId, Dictionary<string, UomEntry> entries)
        {
            var done = new List<string>();
            var errors = new List<string>();
            if (subdItemId <= 0) return (done, errors);

            foreach (var (name, e) in entries.Where(kv => kv.Value.ItemsUomId is int && !string.IsNullOrWhiteSpace(kv.Value.PendingMoveTo)).ToList())
            {
                var mode = e.PendingMoveKeepsQuantity
                    ? STTproject.Features.User.MapItem.Services.QuantityMode.KeepEntered
                    : STTproject.Features.User.MapItem.Services.QuantityMode.KeepStock;
                var result = await transferService.MoveToSavedUnitAsync(e.ItemsUomId!.Value, e.PendingMoveTo!, mode, userContext.UserId ?? 0);
                if (result.Ok)
                    done.Add($"Moved {result.Preview?.Lines ?? 0} invoice lines from {name} to {e.PendingMoveTo} and deleted {name}.");
                else
                    errors.Add($"{name} → {e.PendingMoveTo}: {result.Error} {name} was kept; open the units to try again.");
            }
            return (done, errors);
        }

        private async Task HandleItemRetiredAsync(string? message)
        {
            if (editingSubdItemId == retireItemId) ResetItemForm();
            retireItemId = null;
            retireItemRow = null;
            retireDoneMessage = message;
            await LoadMapTablesAsync();
        }

        /// <summary>A unit's invoice lines were moved and the unit deleted from the UOM window: forget it here too.</summary>
        private async Task HandleUomRetiredAsync(string uomName)
        {
            uomEntries.Remove(uomName);
            inUseUomNames.Remove(uomName);
            await PersistDraftAsync();
            await LoadMapTablesAsync();
        }


        private async Task ReactivateItemAsync(MapSubDistributorItemRow item)
        {
            var result = await mapItemService.SetSubdItemActiveAsync(item.SubdItemId, true, userContext.UserId ?? 0);
            if (!result.IsUpdated)
            {
                itemActionErrorMessage = result.ErrorMessage;
                showErrorModal = true;
                return;
            }
            await LoadMapTablesAsync();
        }

        /// <summary>
        /// Opens the delete pop-up: a plain confirm when no invoice uses the item, otherwise move its lines to another
        /// item (then delete) or deactivate it.
        /// </summary>
        private Task DeleteItemAsync(MapSubDistributorItemRow item)
        {
            retireItemRow = item;
            retireItemId = item.SubdItemId;
            return Task.CompletedTask;
        }

        private Task CancelEditAsync()
        {
            ResetItemForm();
            _ = ClearDraftAsync();
            return Task.CompletedTask;
        }

        private void ShowClearConfirmModal()
        {
            showClearConfirmModal = true;
        }

        private async Task ConfirmClearDraft()
        {
            showClearConfirmModal = false;

            ResetItemForm(persistDraft: false);
            selectedPrincipal = null;
            selectedCompanyItemsFilterString = "All";
            selectedCompanyItemsPPGString = "All";
            selectedCompanyItemsFilter = CompanyItemFilterMode.All;

            StateHasChanged();

            if (userContext.UserId is null)
            {
                return;
            }

            jsModule ??= await JS.InvokeAsync<IJSObjectReference>("import", "/js/salesinvoice.js");
            await jsModule.InvokeVoidAsync("clearSalesInvoiceDraft", GetDraftStorageKey());

            await LoadMapTablesAsync();
        }

        private void CancelClearConfirm()
        {
            showClearConfirmModal = false;
        }

        private async Task ConfirmAction()
        {
            if (pendingConfirmAction == ConfirmActionKind.Add || pendingConfirmAction == ConfirmActionKind.Update)
            {
                // PersistItemAsync handles its own lock
                await PersistItemAsync();
            }
            CancelConfirmation();
        }

        private void CancelConfirmation()
        {
            showConfirmModal = false;
            pendingItem = null;
            pendingConfirmAction = ConfirmActionKind.None;
            modalTitle = string.Empty;
            modalMessage = string.Empty;
            confirmedCompanyItemSummary = null;
        }

        private async Task PersistDraftAsync()
        {
            if (userContext.UserId is null)
            {
                return;
            }

            var draftStore = await draftService.LoadDraftStoreAsync(GetDraftStorageKey());
            draftStore.Drafts[selectedSubdId.ToString()] = new MapItemDraftState
            {
                SelectedSubdId = selectedSubdId,
                ShowAddUomModal = showAddUomModal,
                ItemCode = itemCode,
                ItemName = itemName,
                SelectedPrincipal = selectedPrincipal,
                SelectedDropdownPrincipal = selectedDropdownPrincipal,
                SelectedCompanyItemId = selectedCompanyItemId,
                SelectedCompanyItemDisplayName = selectedCompanyItemDisplayName,
                EditingSubdItemId = editingSubdItemId,
                SelectedCompanyItemsFilterString = selectedCompanyItemsFilterString,
                SelectedCompanyItemsPPGString = selectedCompanyItemsPPGString,
                UomEntries = new Dictionary<string, UomEntry>(uomEntries, StringComparer.OrdinalIgnoreCase)
            };

            await draftService.SaveDraftStoreAsync(GetDraftStorageKey(), draftStore);
        }

        private async Task RestoreDraftStateOnlyAsync()
        {
            if (userContext.UserId is null)
            {
                return;
            }

            var draftStore = await draftService.LoadDraftStoreAsync(GetDraftStorageKey());
            if (!draftStore.Drafts.TryGetValue(selectedSubdId.ToString(), out var draft))
            {
                return;
            }

            itemCode = draft.ItemCode;
            itemName = draft.ItemName;
            showAddUomModal = false;
            selectedPrincipal = draft.SelectedPrincipal;
            selectedDropdownPrincipal = draft.SelectedDropdownPrincipal;
            selectedCompanyItemId = draft.SelectedCompanyItemId;
            selectedCompanyItemDisplayName = draft.SelectedCompanyItemDisplayName;
            editingSubdItemId = draft.EditingSubdItemId;
            selectedCompanyItemsFilterString = draft.SelectedCompanyItemsFilterString ?? "All";
            selectedCompanyItemsPPGString = draft.SelectedCompanyItemsPPGString ?? "All";
            uomEntries = new Dictionary<string, UomEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in draft.UomEntries)
            {
                uomEntries[NormalizeBaseUomName(entry.Key)] = entry.Value;
            }
            availableUoms = uomEntries.Keys.OrderBy(x => x).ToList();

            if (!Enum.TryParse(selectedCompanyItemsFilterString, out CompanyItemFilterMode restoredFilter))
            {
                restoredFilter = CompanyItemFilterMode.All;
            }

            selectedCompanyItemsFilter = restoredFilter;
            UpdateSelectedSubdLocation();

            if (!selectedCompanyItemsPPGString.Equals("All", StringComparison.OrdinalIgnoreCase) &&
                !CompanyItemPPG.Contains(selectedCompanyItemsPPGString, StringComparer.OrdinalIgnoreCase))
            {
                selectedCompanyItemsPPGString = "All";
            }

            ApplyCompanyItemFilters();

            if (selectedCompanyItemId.HasValue)
            {
                await SelectCompanyItem(selectedCompanyItemId.Value);
            }

            StateHasChanged();
        }

        private async Task ClearDraftAsync()
        {
            if (userContext.UserId is null)
            {
                return;
            }

            var draftStore = await draftService.LoadDraftStoreAsync(GetDraftStorageKey());
            if (draftStore.Drafts.Remove(selectedSubdId.ToString()) && draftStore.Drafts.Count > 0)
            {
                await draftService.SaveDraftStoreAsync(GetDraftStorageKey(), draftStore);
                return;
            }

            await draftService.ClearDraftStoreAsync(GetDraftStorageKey());
        }

        private async Task PersistLastSelectedSubdAsync()
        {
            if (userContext.UserId is null)
            {
                return;
            }

            var selectionState = new MapItemSelectionState
            {
                SelectedSubdId = selectedSubdId
            };

            await draftService.SaveSelectionStateAsync(GetLastSelectedSubdStorageKey(), selectionState);
        }

        private async Task RestoreLastSelectedSubdAsync()
        {
            if (userContext.UserId is null || subdList.Count == 0)
            {
                return;
            }

            var selectionState = await draftService.LoadSelectionStateAsync(GetLastSelectedSubdStorageKey());
            if (selectionState is null)
            {
                return;
            }

            if (selectionState.SelectedSubdId != 0 && !subdList.Any(subd => subd.SubDistributorId == selectionState.SelectedSubdId))
            {
                return;
            }

            selectedSubdId = selectionState.SelectedSubdId;
        }

        private void ApplyCompanyItemFilters()
        {
            companyItems = companyItemsAll
                .Where(item => selectedCompanyItemsPPGString.Equals("All", StringComparison.OrdinalIgnoreCase)
                    || item.PPG.Equals(selectedCompanyItemsPPGString, StringComparison.OrdinalIgnoreCase))
                .OrderBy(item => item.CompanyItemCode)
                .ToList();
            UpdateFilteredSubDistributorItems();
        }

        private void CloseErrorModal()
        {
            showErrorModal = false;
            itemActionErrorMessage = null;
        }

        private bool IsBaseUom(string? uomName)
        {
            return string.Equals((uomName ?? string.Empty).Trim(), BaseUomName.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private string NormalizeBaseUomName(string? uomName)
        {
            return IsBaseUom(uomName) ? BaseUomName : (uomName ?? string.Empty).Trim();
        }
    }
}