using System.Windows;

namespace RandomDrawer
{
    /// <summary>
    /// 开源许可（窗口内浮动界面）：展示 MIT 许可与第三方组件声明。
    /// 3.81 起声明文本完全硬编码在 XAML 中（不读语言文件、不读外部文件），用户无法自行修改；
    /// 主题色仍走 DynamicResource，随深浅色主题切换。
    /// </summary>
    public partial class LicensesDialog : FloatingDialogBase
    {
        public LicensesDialog()
        {
            InitializeComponent();
            Loaded += (s, e) => Dispatcher.BeginInvoke(new System.Action(() =>
            {
                try { LicensesScroll.ScrollToTop(); } catch { }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        public static void Show(Window owner)
        {
            var dialog = new LicensesDialog { Owner = owner };
            dialog.ShowDialog();
        }

        private void Close_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    }
}
