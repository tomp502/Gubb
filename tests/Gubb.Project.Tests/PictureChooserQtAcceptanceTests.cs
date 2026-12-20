using System.Reflection;
using Gubb.Controls;
using Gubb.Hosting;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Project.Tests;

[TestFixture]
[NonParallelizable]
public sealed class PictureChooserQtAcceptanceTests
{
    [Test]
    public void PictureChooserTracksSelectedItemsAndClearsThePreview()
    {
        Assembly assembly = Assembly.Load("Gubb.PictureChooser.Qt");
        Type formType = assembly.GetType("Gubb.PictureChooser.Qt.PictureChooserForm", throwOnError: true)!;
        var form = (UiForm)Activator.CreateInstance(formType,
            BindingFlags.Instance | BindingFlags.NonPublic, binder: null, args: [], culture: null)!;

        ShippingBillingBindingAcceptanceTests.RunActualForm(form, window =>
        {
            UiInstance root = window.Content.Root.Children.OfType<UiInstance>().Single();
            ListBox pictures = root.Find<ListBox>("pictures")!;
            Image preview = root.Find<Image>("preview")!;
            Image landscape = root.Find<Image>("landscapeThumbnail")!;
            Image portrait = root.Find<Image>("portraitThumbnail")!;
            Label status = root.Find<Label>("status")!;

            Assert.That(pictures.Items.Select(item => item.Text), Is.EqualTo(new[] { "Landscape", "Portrait", "None" }));
            Assert.That(pictures.SelectedItem, Is.SameAs(pictures.Items[0]));
            Assert.That((landscape.Source!.Width, landscape.Source.Height), Is.EqualTo((128, 80)));
            Assert.That((portrait.Source!.Width, portrait.Source.Height), Is.EqualTo((80, 128)));
            Assert.That(preview.Source, Is.SameAs(landscape.Source));
            Assert.That(status.Text, Is.EqualTo("128 × 80 px"));

            pictures.SelectedItem = pictures.Items[1];
            Assert.That(preview.Source, Is.SameAs(portrait.Source));
            Assert.That(status.Text, Is.EqualTo("80 × 128 px"));

            pictures.SelectedItem = pictures.Items[2];
            Assert.That(preview.Source, Is.Null);
            Assert.That(status.Text, Is.EqualTo("No picture selected"));

            pictures.SelectedItem = pictures.Items[0];
            Assert.That(preview.Source, Is.SameAs(landscape.Source));
            Assert.That(status.Text, Is.EqualTo("128 × 80 px"));
        });
    }
}
