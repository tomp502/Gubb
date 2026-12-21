using Gubb.Hosting;
using Gubb.Contacts;

#if WINDOWS
using Gubb.Hosting.Win32;

GubbApplication.Run(new ContactsForm(), Win32Hosting.CreateGdiRendering());
#else
GubbApplication.Run(new ContactsForm());
#endif
