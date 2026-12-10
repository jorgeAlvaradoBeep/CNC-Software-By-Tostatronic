using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Tostatronic.Cnc.Produccion;

namespace Tostatronic.Cnc.App;

/// <summary>
/// Producción: cola de trabajos, nuevo trabajo (analizar, cotizar, registrar), historial, finanzas y
/// configuración. Una sola instancia, no modal; la ventana principal sigue disponible para fresar.
/// </summary>
public partial class ProduccionWindow : Window, IProduccionDialogos
{
    private readonly ProduccionViewModel _vm;
    private readonly ProduccionService _svc;
    private readonly MainViewModel _main;

    public ProduccionWindow(ProduccionService svc, MainViewModel main)
    {
        InitializeComponent();
        _svc = svc;
        _main = main;
        _vm = new ProduccionViewModel(svc, main, this);
        DataContext = _vm;

        _svc.Cambio += OnCambio;
        _svc.TrabajoManufacturado += OnManufacturado;
        _svc.Mensaje += OnMensaje;
        _svc.EstadoSincronizacion += OnEstadoSync;
        _vm.LimpiarSecreto += () => SecretoBox.Clear();
        ActualizarColumnaSucursal();
        // al abrir o volver a la ventana: traer lo que hayan hecho las otras sucursales
        Activated += (_, _) => _svc.SincronizarSiHaceRato(TimeSpan.FromSeconds(15));
        // una ventana con Owner siempre queda encima de la principal: para dejar ver la principal se minimiza
        // (el botón «Producción…» la vuelve a mostrar)
        _vm.TraerPrincipal += () =>
        {
            WindowState = WindowState.Minimized;
            (Owner ?? Application.Current.MainWindow)?.Activate();
        };
        // cuelga de la ventana principal: el asistente sigue abierto aunque se cierre Producción
        _vm.DosCarasSolicitado += (board, preset, options, folder) =>
        {
            try
            {
                new DosCarasWindow(_main, board, preset, options, folder) { Owner = Owner ?? this }.Show();
            }
            catch (Exception ex)
            {
                Error("No se pudo abrir el asistente de dos caras:\n\n" + ex.Message);
            }
        };
    }

    /// <summary>Deja un ZIP o carpeta en «Nuevo trabajo» y lo analiza (argumento --produccion o arrastrar).</summary>
    public void AbrirOrigen(string ruta) => _vm.AbrirOrigen(ruta);

    private void OnCambio()
    {
        _vm.Refrescar();
        ActualizarColumnaSucursal();
    }

    private void OnEstadoSync() => _vm.ActualizarSync();

    /// <summary>La columna «Sucursal» de la cola solo tiene sentido en modo servidor.</summary>
    private void ActualizarColumnaSucursal() =>
        ColSucursal.Visibility = _svc.EsRemoto ? Visibility.Visible : Visibility.Collapsed;

    private void SecretoBox_PasswordChanged(object sender, RoutedEventArgs e) => _vm.SecretoEdit = SecretoBox.Password;
    private void OnManufacturado(Trabajo t) => _vm.OnTrabajoManufacturado(t);
    private void OnMensaje(string msg) => _vm.EstadoTexto = msg;

    private void Window_Closed(object? sender, EventArgs e)
    {
        _svc.Cambio -= OnCambio;
        _svc.TrabajoManufacturado -= OnManufacturado;
        _svc.Mensaje -= OnMensaje;
        _svc.EstadoSincronizacion -= OnEstadoSync;
    }

    // ---- acomodar la cola con el teclado ----

    /// <summary>Ctrl+↑/↓ mueven el trabajo seleccionado un lugar; Ctrl+Inicio/Fin, al principio o al final.</summary>
    private void ColaGrid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        ICommand? comando = e.Key switch
        {
            Key.Up => _vm.SubirCommand,
            Key.Down => _vm.BajarCommand,
            Key.Home => _vm.SubirAlInicioCommand,
            Key.End => _vm.BajarAlFinalCommand,
            _ => null,
        };
        if (comando == null) return;
        e.Handled = true;
        if (comando.CanExecute(null)) comando.Execute(null);
        EnfocarSeleccionadoDeLaCola();
    }

    /// <summary>
    /// Al mover se reconstruye la lista y la fila que tenía el foco desaparece: se le regresa a la fila
    /// del trabajo movido para poder seguir pulsando la tecla.
    /// </summary>
    private void EnfocarSeleccionadoDeLaCola() =>
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (ColaGrid.SelectedItem is not { } item) return;
            ColaGrid.ScrollIntoView(item);
            ColaGrid.UpdateLayout();
            if (ColaGrid.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow fila)
                fila.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            else
                ColaGrid.Focus();
        }));

    // ---- arrastrar un ZIP o carpeta sobre la ventana ----

    private static string? RutaArrastrada(DragEventArgs e) =>
        e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } rutas
            ? rutas[0]
            : null;

    private void Window_PreviewDragOver(object sender, DragEventArgs e)
    {
        string? r = RutaArrastrada(e);
        e.Effects = r != null && (Directory.Exists(r) || File.Exists(r)) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_PreviewDrop(object sender, DragEventArgs e)
    {
        string? r = RutaArrastrada(e);
        if (r == null) return;
        e.Handled = true;
        _vm.AbrirOrigen(r);
    }

    // ---- configuración: no guardar si algún campo trae texto que no es número ----

    private async void GuardarConfig_Click(object sender, RoutedEventArgs e)
    {
        if (HayErrores(ConfigPanel))
        {
            Error("Hay campos marcados en rojo que no son números válidos (usa punto decimal, p. ej. 8.5). Corrígelos antes de guardar.");
            return;
        }
        var boton = sender as Button;
        if (boton != null) boton.IsEnabled = false;
        try { await _vm.GuardarConfiguracionAsync(); }
        catch (Exception ex) { Error("No se pudo guardar la configuración:\n\n" + ex.Message); }
        finally { if (boton != null) boton.IsEnabled = true; }
    }

    private static bool HayErrores(DependencyObject raiz)
    {
        if (Validation.GetHasError(raiz)) return true;
        int n = VisualTreeHelper.GetChildrenCount(raiz);
        for (int i = 0; i < n; i++)
            if (HayErrores(VisualTreeHelper.GetChild(raiz, i))) return true;
        return false;
    }

    // ---- diálogos ----

    public bool Confirmar(string mensaje, string titulo) =>
        MessageBox.Show(this, mensaje, titulo, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public void Error(string mensaje) =>
        MessageBox.Show(this, mensaje, "Producción", MessageBoxButton.OK, MessageBoxImage.Warning);

    public void Info(string mensaje, string titulo) =>
        MessageBox.Show(this, mensaje, titulo, MessageBoxButton.OK, MessageBoxImage.Information);

    public string? PedirTexto(string titulo, string mensaje, string botonAceptar)
    {
        var caja = new TextBox { Margin = new Thickness(0, 8, 0, 0), MinWidth = 360 };
        var ok = new Button { Content = botonAceptar, IsDefault = true, Style = (Style)FindResource("AccentButton") };
        var no = new Button { Content = "No", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        var botones = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        botones.Children.Add(ok);
        botones.Children.Add(no);
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = mensaje, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 });
        panel.Children.Add(caja);
        panel.Children.Add(botones);
        var w = new Window
        {
            Title = titulo,
            Owner = this,
            Content = panel,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = (Brush)FindResource("BgBrush"),
            ShowInTaskbar = false,
        };
        ok.Click += (_, _) => w.DialogResult = true;
        w.Loaded += (_, _) => caja.Focus();
        return w.ShowDialog() == true ? caja.Text : null;
    }
}
