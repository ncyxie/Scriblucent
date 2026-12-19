using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Xml.Linq;
using Scriblucent.Library;
using Scriblucent.Views.Dashboards;

/// <summary>A dashboard's page as markup, to show parts of it by themselves.</summary>
internal static partial class Program
{
    private static ResourceDictionary? _dashboardLooks;

    /// <summary>Flashcards, quizzes and mind maps share one page. A part of it finds the words and looks of
    /// its kind in the app's resources, and the library it is bound to in the fixture by its name.</summary>
    private static XDocument DashboardSource(string dashboard)
    {
        if (_dashboardLooks is not null) { _app.Resources.MergedDictionaries.Remove(_dashboardLooks); _dashboardLooks = null; }
        if (dashboard == "Notes") return XDocument.Load("Scriblucent/Views/Dashboards/NotesDashboardPage.xaml");
        _app.Resources.MergedDictionaries.Add(_dashboardLooks = new LibraryDashboardPage(DocumentKinds.OfDashboard(dashboard)).Resources);
        var library = dashboard == "Flashcards" ? "FlashcardSets" : dashboard;
        return XDocument.Parse(Regex.Replace(File.ReadAllText("Scriblucent/Views/Dashboards/LibraryDashboardPage.xaml"), @"\{Binding Library\.([\w.]+), ElementName=Page", "{Binding " + library + ".$1"));
    }
}
