using Gubb.Hosting;

namespace Gubb.HelloWorld;

internal sealed class HelloForm : UiForm
{
    internal HelloForm()
        : base("Gubb.HelloWorld.Form.gubb", new UiWindowOptions("Hello World", 640, 400))
    {
    }
}
