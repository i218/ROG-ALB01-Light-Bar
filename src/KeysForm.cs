// Управление ключами API и общие диалоги. C# 5.
using System;
using System.Drawing;
using System.Windows.Forms;

namespace LightBar
{
    static class Dialogs
    {
        public static string Prompt(IWin32Window owner, string text, string value)
        {
            using (Form f = new Form { Text = "LightBar", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(300, 96), MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, Font = new Font("Segoe UI", 9f) })
            {
                Label l = new Label { Text = text, Left = 10, Top = 10, Width = 280 };
                TextBox tb = new TextBox { Text = value, Left = 10, Top = 32, Width = 280 };
                Button ok = new Button { Text = "OK", Left = 130, Top = 62, Width = 75, DialogResult = DialogResult.OK };
                Button cancel = new Button { Text = "Отмена", Left = 215, Top = 62, Width = 75, DialogResult = DialogResult.Cancel };
                f.Controls.AddRange(new Control[] { l, tb, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                return f.ShowDialog(owner) == DialogResult.OK ? tb.Text.Trim() : null;
            }
        }

        /// <summary>Показать новый ключ один раз, с кнопкой копирования.</summary>
        public static void ShowNewKey(IWin32Window owner, string name, string key)
        {
            using (Form f = new Form { Text = "Новый ключ API", FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, ClientSize = new Size(460, 150), MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, Font = new Font("Segoe UI", 9f) })
            {
                Label l = new Label
                {
                    Text = "Ключ «" + name + "» создан. Скопируйте его сейчас: он показывается только один раз, программа хранит лишь его хеш.",
                    Left = 10, Top = 10, Width = 440, Height = 36
                };
                TextBox tb = new TextBox { Text = key, Left = 10, Top = 52, Width = 440, ReadOnly = true, Font = new Font("Consolas", 10f) };
                Label usage = new Label { Text = "Заголовок запроса:  Authorization: Bearer <ключ>", Left = 10, Top = 82, Width = 440, ForeColor = SystemColors.GrayText };
                Button copy = new Button { Text = "Копировать", Left = 254, Top = 112, Width = 110 };
                copy.Click += delegate { try { Clipboard.SetText(key); copy.Text = "Скопировано"; } catch { } };
                Button ok = new Button { Text = "Готово", Left = 370, Top = 112, Width = 80, DialogResult = DialogResult.OK };
                f.Controls.AddRange(new Control[] { l, tb, usage, copy, ok });
                f.AcceptButton = ok; f.CancelButton = ok;
                f.Shown += delegate { tb.SelectAll(); tb.Focus(); };
                f.ShowDialog(owner);
            }
        }
    }

    public class KeysForm : Form
    {
        readonly AppSettings settings;
        readonly Action onChanged;
        readonly ListView list;

        public KeysForm(AppSettings settings, Action onChanged)
        {
            this.settings = settings;
            this.onChanged = onChanged;
            Text = "Ключи API";
            Font = new Font("Segoe UI", 9f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false; MaximizeBox = false; ShowInTaskbar = false;
            ClientSize = new Size(480, 290);

            Controls.Add(new Label
            {
                Text = "Каждая программа, которая управляет лампой через API, получает свой ключ. Отзовите ключ, и она потеряет доступ.",
                Left = 10, Top = 10, Width = 460, Height = 36
            });
            list = new ListView { Left = 10, Top = 50, Width = 460, Height = 190, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false };
            list.Columns.Add("Название", 190);
            list.Columns.Add("Начало ключа", 120);
            list.Columns.Add("Создан", 130);
            Controls.Add(list);

            Button create = new Button { Text = "Создать…", Left = 10, Top = 252, Width = 100 };
            create.Click += delegate { CreateKey(); };
            Button revoke = new Button { Text = "Отозвать", Left = 116, Top = 252, Width = 100 };
            revoke.Click += delegate { RevokeKey(); };
            Button close = new Button { Text = "Закрыть", Left = 370, Top = 252, Width = 100, DialogResult = DialogResult.OK };
            Controls.AddRange(new Control[] { create, revoke, close });
            CancelButton = close;
            Fill();
        }

        void Fill()
        {
            list.Items.Clear();
            foreach (ApiKeyData k in settings.ApiKeys)
            {
                ListViewItem it = new ListViewItem(new[] { k.Name, k.Prefix + "…", k.Created });
                it.Tag = k;
                list.Items.Add(it);
            }
        }

        void CreateKey()
        {
            string name = Dialogs.Prompt(this, "Для чего ключ (название):", "Скрипт");
            if (string.IsNullOrEmpty(name)) return;
            string hash, prefix;
            string key = ApiKeys.Generate(out hash, out prefix);
            settings.ApiKeys.Add(new ApiKeyData { Name = name, Hash = hash, Prefix = prefix, Created = DateTime.Now.ToString("yyyy-MM-dd HH:mm") });
            settings.Save();
            Fill();
            if (onChanged != null) onChanged();
            Dialogs.ShowNewKey(this, name, key);
        }

        void RevokeKey()
        {
            if (list.SelectedItems.Count == 0) return;
            ApiKeyData k = (ApiKeyData)list.SelectedItems[0].Tag;
            if (MessageBox.Show(this, "Отозвать ключ «" + k.Name + "»? Программы с этим ключом сразу потеряют доступ.", "LightBar",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            settings.ApiKeys.Remove(k);
            settings.Save();
            Fill();
            if (onChanged != null) onChanged();
        }
    }
}
