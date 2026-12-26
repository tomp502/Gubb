namespace Gubb.Rendering.Gpu;

internal interface IOpenGLContext : IDisposable
{
    nint GetProcAddress(string name);
    void MakeCurrent();
    void Resize(int width, int height);
    void SwapBuffers();
}
