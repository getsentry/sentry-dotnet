using Sentry.Maui.Internal;
using Sentry.Maui.Tests.Mocks;

namespace Sentry.Maui.Tests;

public partial class MauiEventsBinderTests
{
    [Theory]
    [InlineData(nameof(Element.ChildAdded))]
    [InlineData(nameof(Element.ChildRemoved))]
    public void Element_ChildEvents_AddsBreadcrumb(string eventName)
    {
        // Arrange
        var parent = new ElementWithToString("parent");
        _fixture.Binder.HandleElementEvents(parent);

        var child = new ElementWithToString("child");
        child.AutomationId = "child-automation-id";

        // Act
        parent.RaiseEvent(eventName, new ElementEventArgs(child));

        // Assert
        var crumb = Assert.Single(_fixture.Scope.Breadcrumbs);
        Assert.Equal($"{nameof(ElementWithToString)}.{eventName}", crumb.Message);
        Assert.Equal(BreadcrumbLevel.Info, crumb.Level);
        Assert.Equal(MauiEventsBinder.SystemType, crumb.Type);
        Assert.Equal(MauiEventsBinder.RenderingCategory, crumb.Category);
        crumb.Data.Should().Contain($"{nameof(ElementWithToString)}.Name", "parent");
        crumb.Data.Should().Contain("Element", nameof(ElementWithToString));
        crumb.Data.Should().Contain("Element.Name", "child");
        crumb.Data.Should().Contain("Element.AutomationId", "child-automation-id");
    }

    [Theory]
    [InlineData(nameof(Element.ChildAdded))]
    [InlineData(nameof(Element.ChildRemoved))]
    public void Element_UnbindChildEvents_DoesNotAddBreadcrumb(string eventName)
    {
        // Arrange
        var parent = new MockElement("parent");
        _fixture.Binder.HandleElementEvents(parent);

        var child = new MockElement("child");
        child.AutomationId = "child-automation-id";

        parent.RaiseEvent(eventName, new ElementEventArgs(child));
        Assert.Single(_fixture.Scope.Breadcrumbs); // Sanity check

        _fixture.Binder.HandleElementEvents(parent, bind: false);

        // Act
        parent.RaiseEvent(eventName, new ElementEventArgs(child));

        // Assert
        Assert.Single(_fixture.Scope.Breadcrumbs);
    }

    [Fact]
    public void Element_ParentChanged_AddsBreadcrumb()
    {
        // Arrange
        var element = new MockElement("element")
        {
            Parent = new MockElement("parent")
        };
        _fixture.Binder.HandleElementEvents(element);

        // Act
        element.RaiseEvent(nameof(Application.ParentChanged), EventArgs.Empty);

        // Assert
        var crumb = Assert.Single(_fixture.Scope.Breadcrumbs);
        Assert.Equal($"{nameof(MockElement)}.{nameof(Element.ParentChanged)}", crumb.Message);
        Assert.Equal(BreadcrumbLevel.Info, crumb.Level);
        Assert.Equal(MauiEventsBinder.SystemType, crumb.Type);
        Assert.Equal(MauiEventsBinder.RenderingCategory, crumb.Category);
        crumb.Data.Should().Contain($"{nameof(MockElement)}.Name", "element");
        crumb.Data.Should().Contain("Parent", element.Parent.GetType().Name);
        crumb.Data.Should().Contain("Parent.Name", element.Parent.StyleId);
    }

    [Fact]
    public void Element_UnbindParentChanged_DoesNotAddBreadcrumb()
    {
        // Arrange
        var element = new MockElement("element")
        {
            Parent = new MockElement("parent")
        };
        _fixture.Binder.HandleElementEvents(element);

        element.RaiseEvent(nameof(Application.ParentChanged), EventArgs.Empty);
        Assert.Single(_fixture.Scope.Breadcrumbs); // Sanity check

        _fixture.Binder.HandleElementEvents(element, bind: false);

        // Act
        element.RaiseEvent(nameof(Application.ParentChanged), EventArgs.Empty);

        // Assert
        Assert.Single(_fixture.Scope.Breadcrumbs);
    }

    [Fact]
    public void Element_BindingContextChanged_AddsBreadcrumb()
    {
        // Arrange
        var element = new MockElement("element");
        _fixture.Binder.HandleElementEvents(element);

        var bindingContext = new Group<Customer>("A", new Customer("Ann", "ann@example.com"));

        // Act
        element.BindingContext = bindingContext;

        // Assert
        var crumb = Assert.Single(_fixture.Scope.Breadcrumbs);
        Assert.Equal($"{nameof(MockElement)}.{nameof(Element.BindingContextChanged)}", crumb.Message);
        Assert.Equal(BreadcrumbLevel.Info, crumb.Level);
        Assert.Equal(MauiEventsBinder.SystemType, crumb.Type);
        Assert.Equal(MauiEventsBinder.RenderingCategory, crumb.Category);
        crumb.Data.Should().Contain($"{nameof(MockElement)}.Name", "element");
        crumb.Data.Should().Contain("BindingContext", "Group<Customer>");
    }

    [Fact]
    public void Element_UnbindBindingContextChanged_DoesNotAddBreadcrumb()
    {
        // Arrange
        var element = new MockElement("element");
        _fixture.Binder.HandleElementEvents(element);

        var bindingContext = Substitute.For<object>();
        var otherBindingContext = Substitute.For<object>();

        element.BindingContext = bindingContext;
        Assert.Single(_fixture.Scope.Breadcrumbs); // Sanity check

        _fixture.Binder.HandleElementEvents(element, bind: false);

        // Act
        element.BindingContext = otherBindingContext;

        // Assert
        Assert.Single(_fixture.Scope.Breadcrumbs);
    }

    private record Customer(string Name, string Email);

    private record Group<T>(string Key, T Item);

    private class ElementWithToString(string name) : MockElement(name)
    {
        public override string ToString() => "Ann, ann@example.com";
    }
}
