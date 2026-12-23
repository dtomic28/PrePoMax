// PrePoMax - Copyright (C) 2016-2026 Matej Borovinšek
//
// Licensed under the terms defined in the LICENSE file located in the root directory of this source code.
//
// Source code: https://github.com/PrePoMax/PrePoMax

using CaeGlobals;
using CaeMesh;
using PrePoMax.Rpc;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace PrePoMax
{
    // What the automation server asks the window for: undo and redo, what the user has picked, a picture of the whole window
    // and the buttons in it
    public partial class FrmMain
    {
        // Variables
        private const int PW_RENDERFULLCONTENT = 2;


        // Methods
        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdc, int flags);
        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out WindowRectangle rectangle);
        [StructLayout(LayoutKind.Sequential)]
        private struct WindowRectangle { public int Left, Top, Right, Bottom; }

        // Undo
        public bool IsCadModeActive { get { return _cadMode != null && _cadMode.IsActive; } }
        // Called on the thread of the call, as the undo of the menu is run on one of its own
        public void UndoForAutomation(int numOfCommands)
        {
            RunHistoryChange(() => _controller.UndoCommands(Commands.RegenerateTypeEnum.All, numOfCommands));
        }
        public void RedoForAutomation(int numOfCommands)
        {
            RunHistoryChange(() => { for (int i = 0; i < numOfCommands; i++) _controller.RedoHistory(); });
        }
        private void RunHistoryChange(Action action)
        {
            InvokeIfRequired(() => { _modelTree.ScreenUpdating = false; });
            try { action(); }
            finally
            {
                InvokeIfRequired(() =>
                {
                    _modelTree.ScreenUpdating = true;
                    _modelTree.RegenerateTree(_controller.Model, _controller.Jobs, _controller.CurrentResult);
                    SetMenuAndToolStripVisibility();
                    RedrawSelectedSymbols();
                });
            }
        }

        // Selection
        /// <summary>
        /// The geometry the user has picked for an edit of the CAD mode, or null.
        /// </summary>
        public int[] GetCadModePickedGeometryIds()
        {
            return _cadMode == null ? null : _cadMode.GetPickedGeometryIds();
        }
        public string[] GetCadModePickedPartNames()
        {
            return _cadMode == null ? null : _cadMode.GetPickedPartNames();
        }
        public string GetCadModeToolName()
        {
            return _cadMode == null ? null : _cadMode.ToolName;
        }
        public NamedClass[] GetSelectedTreeItems()
        {
            return _modelTree.GetSelectedItems();
        }
        public string GetOpenDialogTitle()
        {
            Form form = GetOpenAutomationBlockingForm();
            return form == null ? null : form.Text;
        }

        // Picture
        /// <summary>
        /// Writes a picture of the window with the dialogs that are open over it. The window may be covered by others, but not
        /// minimized.
        /// </summary>
        public void SaveWindowScreenshot(string fileName)
        {
            if (!Visible || WindowState == FormWindowState.Minimized)
                throw new CaeException("The window is hidden or minimized, so there is no picture of it.");
            //
            // The message boxes are native windows on top of everything; what one asks is often why the application waits
            List<IntPtr> windows = new List<IntPtr>() { Handle };
            // The dialogs in the order they were opened, the last one on top
            foreach (Form form in Application.OpenForms)
                if (form != this && form.Visible && form.TopLevel && form.WindowState != FormWindowState.Minimized &&
                    form.Opacity > 0) windows.Add(form.Handle);
            windows.AddRange(GetOpenNativeDialogs());
            Rectangle[] bounds = windows.Select(GetWindowBounds).ToArray();
            Rectangle all = bounds.Aggregate(Rectangle.Union);
            using (Bitmap picture = new Bitmap(all.Width, all.Height, PixelFormat.Format24bppRgb))
            using (Graphics graphics = Graphics.FromImage(picture))
            {
                graphics.Clear(Color.White);
                for (int i = 0; i < windows.Count; i++)
                {
                    using (Bitmap part = new Bitmap(Math.Max(1, bounds[i].Width), Math.Max(1, bounds[i].Height)))
                    {
                        using (Graphics partGraphics = Graphics.FromImage(part))
                        {
                            IntPtr hdc = partGraphics.GetHdc();
                            try { PrintWindow(windows[i], hdc, PW_RENDERFULLCONTENT); }
                            finally { partGraphics.ReleaseHdc(hdc); }
                        }
                        graphics.DrawImageUnscaled(part, bounds[i].X - all.X, bounds[i].Y - all.Y);
                    }
                }
                picture.Save(fileName, ImageFormat.Png);
            }
        }
        private static Rectangle GetWindowBounds(IntPtr window)
        {
            WindowRectangle rectangle;
            GetWindowRect(window, out rectangle);
            return Rectangle.FromLTRB(rectangle.Left, rectangle.Top, Math.Max(rectangle.Left + 1, rectangle.Right),
                                      Math.Max(rectangle.Top + 1, rectangle.Bottom));
        }
        private static List<IntPtr> GetOpenNativeDialogs()
        {
            List<IntPtr> dialogs = new List<IntPtr>();
            EnumThreadWindowsCallback callback = delegate (IntPtr window, IntPtr parameter)
            {
                StringBuilder className = new StringBuilder(64);
                GetClassName(window, className, className.Capacity);
                // The one on top comes first, and is drawn last
                if (IsWindowVisible(window) && className.ToString() == "#32770") dialogs.Insert(0, window);
                return true;
            };
            EnumThreadWindows(GetCurrentThreadId(), callback, IntPtr.Zero);
            GC.KeepAlive(callback);
            return dialogs;
        }

        // Buttons
        // The buttons that can be seen, by the window they are in. An open modal dialog keeps the others from being clicked
        public List<(string Window, string Name, bool IsEnabled, Action Click)> GetAutomationButtons()
        {
            var buttons = new List<(string, string, bool, Action)>();
            Form modal = Application.OpenForms.OfType<Form>().LastOrDefault(form => form.Visible && form.Modal);
            foreach (Form form in Application.OpenForms.OfType<Form>().ToArray())
            {
                if (!form.Visible || !form.TopLevel) continue;
                AddAutomationButtons(form == this ? "main" : form.Text, form, modal == null || form == modal, buttons);
            }
            return buttons;
        }
        private void AddAutomationButtons(string window, Control parent, bool isReachable,
                                                 List<(string, string, bool, Action)> buttons)
        {
            foreach (Control control in parent.Controls)
            {
                if (!control.Visible) continue;
                bool isEnabled = isReachable && control.Enabled;
                if (control is ButtonBase button)
                {
                    string name = !string.IsNullOrWhiteSpace(button.Text) ? button.Text.Replace("&", "") :
                                  !string.IsNullOrWhiteSpace(button.AccessibleName) ? button.AccessibleName : button.Name;
                    // PerformClick does nothing on a button that never takes the focus, as those of the CAD mode
                    if (!string.IsNullOrWhiteSpace(name))
                        buttons.Add((window, name, isEnabled, () => InvokeOnClick(button, EventArgs.Empty)));
                }
                else if (control is ToolStrip strip && !(control is MenuStrip) && !(control is StatusStrip))
                {
                    foreach (ToolStripItem item in strip.Items)
                    {
                        if (!item.Visible || !(item is ToolStripButton)) continue;
                        string name = item.Text;
                        if (string.IsNullOrWhiteSpace(name)) name = item.ToolTipText;
                        if (string.IsNullOrWhiteSpace(name)) name = item.Name;
                        buttons.Add((window, name.Replace("&", ""), isEnabled && item.Enabled, item.PerformClick));
                    }
                }
                AddAutomationButtons(window, control, isEnabled, buttons);
            }
        }
        // Clicked after the call has been answered, as a dialog the button opens would keep the call waiting for the user
        public void ClickForAutomation(Action click)
        {
            BeginInvoke((Action)(() =>
            {
                try { click(); }
                catch (Exception ex) { ExceptionTools.Show(this, ex); }
            }));
        }
    }
}
