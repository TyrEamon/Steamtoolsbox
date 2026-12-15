using System.Windows.Forms;

namespace SteamToolbox.UI.Pages
{
    public abstract class PageBase : UserControl
    {
        protected PageBase()
        {
            Dock = DockStyle.Fill;
            BackColor = Theme.Bg;
            Padding = new Padding(24, 20, 24, 20);
            AutoScroll = true;
        }

        /// <summary>切回本页或数据更新时调用。不得在此产生对真实目录的写入。</summary>
        public abstract void RefreshView();
    }
}
