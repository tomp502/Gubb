using System.Collections.Generic;
using System.Threading;
using Gubb.Controls;
using Gubb.Drawing;
using Gubb.Styling;
using Gubb.Ui;
using NUnit.Framework;

namespace Gubb.Tests;

[TestFixture]
public sealed class LabelTests
{
    [TestCase(0)]
    [TestCase(-1)]
    [TestCase(double.NaN)]
    [TestCase(double.PositiveInfinity)]
    public void RejectsInvalidFontSizes(double fontSize)
    {
        var label = new Label();

        Assert.That(() => label.FontSize = fontSize, Throws.TypeOf<ArgumentOutOfRangeException>());
    }

    [Test]
    public void PlainTextAndFontAdmissionKeepExactLimitsAndRejectInvalidChangesAtomically()
    {
        var label = new Label { Text = "starting text", FontSize = 18 };
        var notifications = 0;
        label.AttachTreeWithChangeDetails((_, _) => notifications++);

        string maximumText = new('x', 4096);
        label.Text = maximumText;
        label.FontSize = 256;
        Assert.That(label.Text, Is.EqualTo(maximumText));
        Assert.That(label.FontSize, Is.EqualTo(256));

        foreach (string invalidText in new[]
        {
            new string('x', 4097), "before\0after", "\uD800", "\uDC00", "\uD800x"
        })
        {
            int beforeNotifications = notifications;
            Assert.That(() => label.Text = invalidText, Throws.TypeOf<ArgumentException>());
            Assert.That(label.Text, Is.EqualTo(maximumText));
            Assert.That(notifications, Is.EqualTo(beforeNotifications));
        }

        int beforeInvalidFont = notifications;
        Assert.That(() => label.FontSize = 257, Throws.TypeOf<ArgumentOutOfRangeException>());
        Assert.That(label.FontSize, Is.EqualTo(256));
        Assert.That(notifications, Is.EqualTo(beforeInvalidFont));

        label.Text = "e\u0301 \u03A9 \U0001F642\t\r\n";
        Assert.That(label.Text, Is.EqualTo("e\u0301 \u03A9 \U0001F642\t\r\n"));
        label.Detach();
    }

    [Test]
    public void LegacyFontFamilyConvenienceKeepsEmptyRequestWhileLocalStyleRemainsCssValidated()
    {
        var label = new Label();
        Assert.That(label.FontFamily, Is.Null);

        label.FontFamily = string.Empty;
        Assert.That(label.FontFamily, Is.Empty);
        Assert.That(label.ActiveFontFamily, Is.Empty);
        Assert.That(() => label.LocalStyle.Set(StyleProperties.FontFamily, string.Empty),
            Throws.TypeOf<ArgumentOutOfRangeException>());

        label.FontFamily = null;
        Assert.That(label.FontFamily, Is.Null);
        Assert.That(label.HasLocalFontFamily, Is.False);
    }

    [Test]
    public void FontFamilyRequestsKeepDrawingIdentityAcrossConvenienceStyleAndThemeReset()
    {
        var root = new UiRoot();
        root.SetThemeStyleSheets([new StyleSheet([
            new StyleRule(".font-family-capture",
                new StyleDeclaration<string?>(StyleProperties.FontFamily,
                    StyleValue<string?>.From("Theme Sans")))
        ], ThemeAppearance.Light)]);
        var label = new Label { Text = "font family request" };
        label.AddClass("font-family-capture");
        root.AddChild(label);
        var resolver = new StyleResolver();
        resolver.Update(root);

        LabelDrawing themeDrawing = (LabelDrawing)label.CaptureDrawing();
        Assert.That(themeDrawing.FontFamily, Is.EqualTo("Theme Sans"));
        Assert.That(themeDrawing.FontFamilyRequestIdentity, Is.SameAs(themeDrawing.FontFamily));

        label.FontFamily = "Convenience Sans";
        LabelDrawing convenienceDrawing = (LabelDrawing)label.CaptureDrawing();
        Assert.That(convenienceDrawing.FontFamily, Is.EqualTo("Convenience Sans"));
        Assert.That(convenienceDrawing.FontFamilyRequestIdentity, Is.Not.SameAs(themeDrawing.FontFamilyRequestIdentity));

        label.FontFamily = "Convenience Sans";
        LabelDrawing equalConvenienceDrawing = (LabelDrawing)label.CaptureDrawing();
        Assert.That(equalConvenienceDrawing.FontFamilyRequestIdentity,
            Is.SameAs(convenienceDrawing.FontFamilyRequestIdentity), "An equal convenience assignment retains its request identity.");

        label.LocalStyle.Set(StyleProperties.FontFamily, "Direct Sans");
        LabelDrawing directStyleDrawing = (LabelDrawing)label.CaptureDrawing();
        Assert.That(directStyleDrawing.FontFamily, Is.EqualTo("Direct Sans"));
        Assert.That(directStyleDrawing.FontFamilyRequestIdentity,
            Is.Not.SameAs(convenienceDrawing.FontFamilyRequestIdentity), "A changed direct local style gets a new font request identity.");

        label.LocalStyle.Set(StyleProperties.FontFamily, "Direct Sans");
        LabelDrawing equalDirectStyleDrawing = (LabelDrawing)label.CaptureDrawing();
        Assert.That(equalDirectStyleDrawing.FontFamilyRequestIdentity, Is.SameAs(directStyleDrawing.FontFamilyRequestIdentity));

        label.FontFamily = null;
        resolver.Update(root);
        LabelDrawing restoredThemeDrawing = (LabelDrawing)label.CaptureDrawing();
        Assert.That(label.HasLocalFontFamily, Is.False);
        Assert.That(label.ActiveFontFamily, Is.EqualTo("Theme Sans"));
        Assert.That(restoredThemeDrawing.FontFamily, Is.EqualTo("Theme Sans"));
        Assert.That(restoredThemeDrawing.FontFamilyRequestIdentity, Is.SameAs(themeDrawing.FontFamilyRequestIdentity));

        Assert.That(themeDrawing.FontFamily, Is.EqualTo("Theme Sans"));
        Assert.That(convenienceDrawing.FontFamily, Is.EqualTo("Convenience Sans"));
        Assert.That(directStyleDrawing.FontFamily, Is.EqualTo("Direct Sans"));
        Assert.That(themeDrawing.FontFamilyRequestIdentity, Is.SameAs(themeDrawing.FontFamily));
    }

    [Test]
    public void AttachedLabelNotifiesOnlyForChangedTextAndForeground()
    {
        var label = new Label { Foreground = new RgbaColor(255, 255, 255, 255) };
        var notifications = new List<(string Text, RgbaColor Foreground)>();
        label.AttachTreeWithChangeDetails((_, _) => notifications.Add((label.Text, label.Foreground)));
        var attachedNotifications = notifications.Count;

        label.Text = string.Empty;
        Assert.That(notifications.Count, Is.EqualTo(attachedNotifications));
        label.Foreground = new RgbaColor(255, 255, 255, 255);
        Assert.That(notifications.Count, Is.EqualTo(attachedNotifications));

        label.FontFamily = "Startup";
        label.FontSize = 24;
        var configuredNotifications = notifications.Count;
        Assert.That(configuredNotifications, Is.GreaterThan(attachedNotifications));

        label.Text = "changed";
        var changedTextNotifications = notifications.Count;
        Assert.That(changedTextNotifications, Is.GreaterThan(configuredNotifications));
        label.Text = "changed";
        Assert.That(notifications.Count, Is.EqualTo(changedTextNotifications));

        label.Text = string.Empty;
        var clearedTextNotifications = notifications.Count;
        Assert.That(clearedTextNotifications, Is.GreaterThan(changedTextNotifications));

        label.Foreground = new RgbaColor(1, 2, 3, 255);
        var changedForegroundNotifications = notifications.Count;
        Assert.That(changedForegroundNotifications, Is.GreaterThan(clearedTextNotifications));
        label.Foreground = new RgbaColor(1, 2, 3, 255);
        Assert.That(notifications.Count, Is.EqualTo(changedForegroundNotifications));
        label.Foreground = new RgbaColor(255, 255, 255, 255);
        Assert.That(notifications.Count, Is.GreaterThan(changedForegroundNotifications));
        Assert.That(notifications, Does.Contain(("changed", new RgbaColor(255, 255, 255, 255))));
        Assert.That(notifications, Does.Contain((string.Empty, new RgbaColor(1, 2, 3, 255))));
        Assert.That(notifications[^1], Is.EqualTo((string.Empty, new RgbaColor(255, 255, 255, 255))));

        label.Detach();
    }

    [Test]
    public void AttachedLabelRejectsEveryCrossThreadPropertyAccessBeforeValidationOrMutation()
    {
        var label = new Label { Text = "initial", FontFamily = "Initial", FontSize = 14, Foreground = new RgbaColor(4, 5, 6, 255) };
        var notifications = 0;
        label.AttachTreeWithChangeDetails((_, _) => notifications++);

        Action[] accesses =
        [
            () => _ = label.Text,
            () => label.Text = "initial",
            () => label.Text = null!,
            () => _ = label.FontFamily,
            () => label.FontFamily = "Changed",
            () => _ = label.FontSize,
            () => label.FontSize = 14,
            () => label.FontSize = double.NaN,
            () => _ = label.Foreground,
            () => label.Foreground = new RgbaColor(4, 5, 6, 255),
            () => label.Foreground = new RgbaColor(255, 255, 255, 255)
        ];

        foreach (var access in accesses)
        {
            Assert.That(RunOnWorker(access), Is.TypeOf<InvalidOperationException>());
        }

        Assert.That(label.Text, Is.EqualTo("initial"));
        Assert.That(label.FontFamily, Is.EqualTo("Initial"));
        Assert.That(label.FontSize, Is.EqualTo(14));
        Assert.That(label.Foreground, Is.EqualTo(new RgbaColor(4, 5, 6, 255)));
        Assert.That(notifications, Is.Zero);
        label.Detach();
    }

    [Test]
    public void AttachValidationAndDetachedCrossThreadUse()
    {
        var label = new Label();
        Assert.That(() => label.AttachTreeWithChangeDetails(null!), Throws.TypeOf<ArgumentNullException>());

        label.AttachTreeWithChangeDetails((_, _) => { });
        Assert.That(() => label.AttachTreeWithChangeDetails((_, _) => { }), Throws.TypeOf<InvalidOperationException>());
        Assert.That(RunOnWorker(label.Detach), Is.TypeOf<InvalidOperationException>());
        label.Detach();

        Exception? workerError = null;
        var worker = new Thread(() =>
        {
            try
            {
                label.Text = "worker";
                label.FontFamily = "Worker";
                label.FontSize = 18;
                label.Foreground = new RgbaColor(8, 9, 10, 255);
            }
            catch (Exception exception)
            {
                workerError = exception;
            }
        });
        worker.Start();
        worker.Join();

        Assert.That(workerError, Is.Null);
        Assert.That(label.Text, Is.EqualTo("worker"));
        Assert.That(label.FontFamily, Is.EqualTo("Worker"));
        Assert.That(label.FontSize, Is.EqualTo(18));
        Assert.That(label.Foreground, Is.EqualTo(new RgbaColor(8, 9, 10, 255)));
    }

    private static Exception? RunOnWorker(Action action)
    {
        Exception? error = null;
        var worker = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                error = exception;
            }
        });

        worker.Start();
        worker.Join();
        return error;
    }
}
