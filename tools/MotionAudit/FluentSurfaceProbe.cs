using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;

internal static partial class Program
{
    // Production layout/resources, without application handlers or editor services/user-data operations.
    private static void StripFixtureEvents(XElement wrapper)
    {
        foreach (var setter in wrapper.Descendants().Where(node => node.Name.LocalName == "EventSetter").ToArray()) setter.Remove();
        foreach (var node in wrapper.DescendantsAndSelf())
        {
            // Loose fixture loading cannot reproduce BAML's unshared resource factory semantics.
            node.Attribute(XName.Get("Shared", "http://schemas.microsoft.com/winfx/2006/xaml"))?.Remove();
            var ns = node.Name.NamespaceName;
            var type = ns.StartsWith("clr-namespace:")
                ? typeof(FeatureWindowShell).Assembly.GetType(ns[14..].Split(';')[0] + "." + node.Name.LocalName)
                : typeof(Control).Assembly.GetType("System.Windows.Controls." + node.Name.LocalName)
                  ?? typeof(Control).Assembly.GetType("System.Windows.Controls.Primitives." + node.Name.LocalName);
            foreach (var attribute in node.Attributes().Where(attribute => !attribute.IsNamespaceDeclaration &&
                attribute.Name.NamespaceName.Length == 0 && type?.GetEvent(attribute.Name.LocalName) is not null).ToArray()) attribute.Remove();
        }
    }
}
