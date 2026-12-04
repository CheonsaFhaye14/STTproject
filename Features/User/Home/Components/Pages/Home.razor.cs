using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using STTproject.Data;
using STTproject.Services;
using STTproject.Services.Diagnostics;

namespace STTproject.Features.User.Home.Components.Pages
{
    public partial class Home
    {
        protected int userid;
        protected string UserFullName = string.Empty;

        protected List<SubDistributor> subdList = new();

        protected bool isNavigating;
        protected string navigatingTitle = "Loading…";

        // Performance measurement for this page visit; RecentActivityTable receives it as a cascading value.
        protected PageVisit? visit;

        /// <summary>
        /// Small header data loaded during prerendering and carried into the live page, so it isn't loaded twice.
        /// Tagged with the user it was loaded for; the live page uses it only if that matches the signed-in user.
        /// It only avoids a reload: it never decides access.
        /// </summary>
        public sealed class HomeHeaderState
        {
            public int UserId { get; set; }
            public string FullName { get; set; } = string.Empty;
            public List<SubDistributor> Subds { get; set; } = new();
        }

        [PersistentState]
        public HomeHeaderState? Header { get; set; }

        protected override void OnAfterRender(bool firstRender)
        {
            if (firstRender) visit?.Mark("first interactive render");
        }

        public void Dispose() => visit?.Dispose();

        // Runs once per component instance (the page has no parameters). Prerendering and the live page are two
        // instances: the prerender loads the header, the live instance reuses it when it belongs to the same user.
        protected override async Task OnInitializedAsync()
        {
            visit = Metrics.StartVisit("Home");
            using var _ = visit?.Measure("Home.OnInitialized");
            if (!userContext.UserId.HasValue)
            {
                Navigation.NavigateTo("/");
                return;
            }

            userid = userContext.UserId.Value;

            if (Header is { } carried && carried.UserId == userid)
            {
                UserFullName = carried.FullName;
                subdList = carried.Subds;
                visit?.Mark("header reused from prerender");
                return;
            }

            // Nothing carried over, or it belongs to another user: load fresh.
            Header = null;
            UserFullName = string.Empty;

            var user = await visit.TimeAsync("Home.User", () => homeService.GetUserAsync(userid));
            if (user != null)
            {
                UserFullName = user.FullName;
            }

            subdList = await visit.TimeAsync("Home.Subds", () => homeService.GetSubDistributorsAsync(userid));

            Header = new HomeHeaderState { UserId = userid, FullName = UserFullName, Subds = subdList };
        }

        Task InputSalesInvoice(int subDistributorId) =>
            // Force full page reload to ensure component lifecycle runs properly
            NavigateWithLoadingAsync($"/salesinvoice/{subDistributorId}", "Opening sales invoice…");

        Task GoToMapItems() =>
            NavigateWithLoadingAsync("/mapitem", "Opening Map Items…");

        /// <summary>
        /// Shows the LoadingOverlay, then does a full page load.
        /// The overlay stays up until the browser leaves the page, and extra clicks are ignored.
        /// </summary>
        private async Task NavigateWithLoadingAsync(string url, string title)
        {
            if (isNavigating)
            {
                return;
            }

            isNavigating = true;
            navigatingTitle = title;
            StateHasChanged();
            await Task.Yield(); // let the overlay render before the page starts unloading

            Navigation.NavigateTo(url, forceLoad: true);
        }
    }
}