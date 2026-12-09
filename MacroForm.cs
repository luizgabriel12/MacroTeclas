using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Windows.Forms;

namespace MacroTeclas
{
    internal sealed class MacroForm : Form
    {
        private const int WaitColumn = 1;
        private const int EveryColumn = 2;
        private const int BurstColumn = 3;
        private const int DefaultDelayMs = 100;
        private static readonly Color Ink = Color.FromArgb(29, 41, 62);
        private static readonly Color Muted = Color.FromArgb(73, 88, 111);
        private static readonly Color Accent = Color.FromArgb(38, 79, 185);
        private static readonly Color Frame = Color.FromArgb(213, 221, 233);
        private static readonly Color Sidebar = Color.FromArgb(239, 243, 249);
        private static readonly Color Error = Color.FromArgb(160, 44, 39);

        private readonly MacroStore store;
        private readonly InputHook input;
        private readonly Playback playback;
        private readonly ListView list = new ListView();
        private readonly TextBox nameBox = new TextBox();
        private readonly CheckBox repeatBox = new CheckBox();
        private readonly DataGridView steps = new DataGridView();
        private readonly ContextMenuStrip clickMenu = new ContextMenuStrip();
        private readonly Label shortcutLabel = new Label();
        private readonly Label status = new Label();
        private readonly Button bindButton;
        private readonly Button removeShortcutButton;
        private readonly Button addButton;
        private readonly Button addClickButton;
        private readonly Button upButton;
        private readonly Button downButton;
        private readonly Button removeButton;
        private readonly Button toggleEnabledButton;
        private readonly Button deleteButton;
        private List<MacroDefinition> macros = new List<MacroDefinition>();
        private Guid? editingId;
        private KeyStroke shortcut;
        private KeyCapture capture;
        private bool capturingShortcut;
        private bool keyboardReady;
        private bool updating;
        private bool dirty;
        private volatile bool closing;

        public MacroForm(MacroStore store)
        {
            this.store = store;
            input = new InputHook(id => OnUi(() => ToggleMacro(id)));
            playback = new Playback(OnUi);

            Text = "MacroTeclas";
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Font;
            Font = new Font("Segoe UI", 10f);
            BackColor = Color.White;
            ForeColor = Ink;
            ClientSize = new Size(852, 502);
            MinimumSize = new Size(796, 476);

            bindButton = Button("Associar tecla", () => BeginCapture(true), 142);
            removeShortcutButton = Button("Remover atalho", RemoveShortcut, 136);
            addButton = Button("Adicionar tecla", () => BeginCapture(false), 126);
            addClickButton = Button("Adicionar clique", ShowClickMenu, 131);
            upButton = Button("Subir", () => MoveStep(-1), 52);
            downButton = Button("Descer", () => MoveStep(1), 60);
            removeButton = Button("Remover", RemoveStep, 72);
            toggleEnabledButton = Button("Desativar macro", ToggleEnabled, 142);
            deleteButton = Button("Excluir macro", DeleteMacro, 121);
            foreach (int button in new[] { MouseButtonId.Left, MouseButtonId.Right, MouseButtonId.Middle, MouseButtonId.Side1, MouseButtonId.Side2 })
            {
                var action = new KeyStroke { MouseButton = button };
                clickMenu.Items.Add(NativeKeyboard.DisplayName(action), null, (_, __) => AddAction(action));
            }
            Controls.Add(BuildLayout());

            nameBox.TextChanged += delegate { MarkEdited(); };
            repeatBox.CheckedChanged += delegate { MarkEdited(); };
            steps.CellValueChanged += delegate { MarkEdited(); };
            steps.CurrentCellDirtyStateChanged += delegate { if (steps.IsCurrentCellDirty) MarkEdited(); };
            steps.SelectionChanged += delegate { UpdateStepButtons(); };
            list.SelectedIndexChanged += delegate { SelectMacro(); };
            playback.Changed += RefreshStates;
            playback.Failed += message => ShowStatus(message, true);

            LoadSavedMacros();
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try
            {
                input.SetShortcuts(macros);
                input.Start();
                keyboardReady = true;
                if (!input.MouseReady) ShowStatus("O Windows permitiu atalhos de teclado, mas a captura dos botões do mouse está indisponível.", true);
            }
            catch (Win32Exception)
            {
                ShowStatus("O Windows não permitiu a captura de teclas. Feche e abra o MacroTeclas para tentar novamente.", true);
            }

            bindButton.Enabled = addButton.Enabled = keyboardReady;
            nameBox.Focus();
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            playback.PauseAll();
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (capture != null) CancelCapture(true);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && !ConfirmChange()) e.Cancel = true;
            base.OnFormClosing(e);
            if (e.Cancel) return;

            closing = true;
            CancelCapture(false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed)
            {
                closing = true;
                playback.Dispose();
                input.Dispose();
                clickMenu.Dispose();
            }
            base.Dispose(disposing);
        }

        private Control BuildLayout()
        {
            var root = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Fill, Margin = Padding.Empty };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 250));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.Controls.Add(BuildSidebar(), 0, 0);
            root.Controls.Add(BuildEditor(), 1, 0);
            return root;
        }

        private Control BuildSidebar()
        {
            var panel = new TableLayoutPanel
            {
                RowCount = 3, ColumnCount = 1, Dock = DockStyle.Fill, Padding = new Padding(16, 17, 16, 16),
                Margin = Padding.Empty, BackColor = Sidebar
            };
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));

            var title = Label("Macros");
            title.Font = new Font(Font.FontFamily, 15f, FontStyle.Bold);
            title.Margin = Padding.Empty;
            panel.Controls.Add(title, 0, 0);

            list.Name = "MacroList";
            list.AccessibleName = "Macros salvas";
            list.View = View.Details;
            list.Dock = DockStyle.Fill;
            list.MultiSelect = false;
            list.FullRowSelect = true;
            list.HideSelection = false;
            list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
            list.Margin = Padding.Empty;
            list.ForeColor = Ink;
            list.Columns.Add("Nome", 109);
            list.Columns.Add("Estado", 91);
            panel.Controls.Add(list, 0, 1);

            var create = Button("Nova macro", NewMacro, 111);
            create.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
            create.Margin = Padding.Empty;
            panel.Controls.Add(create, 0, 2);
            return panel;
        }

        private Control BuildEditor()
        {
            var panel = new TableLayoutPanel
            {
                RowCount = 9, ColumnCount = 1, Dock = DockStyle.Fill, Padding = new Padding(22, 19, 22, 13),
                Margin = Padding.Empty, BackColor = Color.White
            };
            foreach (int height in new[] { 24, 37, 43, 29, 39 }) panel.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 51));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));

            var nameLabel = Label("Nome da macro");
            nameLabel.Font = new Font(Font, FontStyle.Bold);
            panel.Controls.Add(nameLabel, 0, 0);
            nameBox.AccessibleName = "Nome da macro";
            nameBox.Name = "MacroName";
            nameBox.Dock = DockStyle.Top;
            nameBox.Margin = new Padding(0, 0, 0, 8);
            nameBox.MaxLength = 100;
            panel.Controls.Add(nameBox, 0, 1);

            shortcutLabel.Text = "Sem atalho";
            shortcutLabel.AutoSize = false;
            shortcutLabel.Size = new Size(136, 32);
            shortcutLabel.TextAlign = ContentAlignment.MiddleCenter;
            shortcutLabel.AutoEllipsis = true;
            shortcutLabel.BackColor = Sidebar;
            shortcutLabel.Margin = new Padding(0, 1, 8, 0);
            repeatBox.Text = "Repetir sequência";
            repeatBox.Name = "RepeatMacro";
            repeatBox.Width = 154;
            repeatBox.Dock = DockStyle.Right;
            panel.Controls.Add(Row(bindButton, shortcutLabel, removeShortcutButton), 0, 2);

            var stepLabel = Label("Ações da macro");
            stepLabel.Font = new Font(Font, FontStyle.Bold);
            stepLabel.Dock = DockStyle.Left;
            var stepHeader = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            stepHeader.Controls.Add(stepLabel);
            stepHeader.Controls.Add(repeatBox);
            panel.Controls.Add(stepHeader, 0, 3);
            panel.Controls.Add(Row(addButton, addClickButton, upButton, downButton, removeButton), 0, 4);

            steps.Name = "MacroSteps";
            steps.AccessibleName = "Ações da macro";
            steps.Dock = DockStyle.Fill;
            steps.Margin = Padding.Empty;
            steps.BackgroundColor = Color.White;
            steps.GridColor = Frame;
            steps.AllowUserToAddRows = false;
            steps.AllowUserToDeleteRows = false;
            steps.AllowUserToResizeRows = false;
            steps.RowHeadersVisible = false;
            steps.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            steps.ColumnHeadersHeight = 31;
            steps.RowTemplate.Height = 29;
            steps.EnableHeadersVisualStyles = false;
            steps.ColumnHeadersDefaultCellStyle.BackColor = Sidebar;
            steps.ColumnHeadersDefaultCellStyle.ForeColor = Ink;
            steps.DefaultCellStyle.ForeColor = Ink;
            steps.DefaultCellStyle.SelectionBackColor = Color.FromArgb(221, 232, 254);
            steps.DefaultCellStyle.SelectionForeColor = Ink;
            steps.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            steps.MultiSelect = false;
            steps.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "Key", HeaderText = "Ação", ReadOnly = true,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, SortMode = DataGridViewColumnSortMode.NotSortable
            });
            steps.Columns.Add(IntervalColumn("Wait", "Espera após (ms)", 135));
            steps.Columns[WaitColumn].ToolTipText = "Para uma ação com A cada (ms), as demais aguardam este tempo depois que o botão ou a tecla é solto.";
            steps.Columns.Add(IntervalColumn("Every", "A cada (ms)", 109));
            steps.Columns[EveryColumn].ToolTipText = "Executa a ação ao iniciar, ao retomar e no intervalo definido.";
            steps.Columns.Add(IntervalColumn("Burst", "Toque a cada (ms)", 144));
            steps.Columns[BurstColumn].ToolTipText = "Informe o intervalo entre os toques durante a espera. Deixe em branco para o toque único.";
            panel.Controls.Add(steps, 0, 5);

            var intervalHint = Label("Preencha Toque a cada (ms) para repetir a ação durante a espera.");
            intervalHint.ForeColor = Muted;
            intervalHint.Margin = new Padding(0, 7, 0, 0);
            panel.Controls.Add(intervalHint, 0, 6);

            var save = Button("Salvar", () => SaveEditor(), 92, true);
            var actions = Row(save, toggleEnabledButton, deleteButton);
            actions.FlowDirection = FlowDirection.RightToLeft;
            actions.Padding = new Padding(0, 10, 0, 0);
            save.Margin = Padding.Empty;
            toggleEnabledButton.Margin = new Padding(0, 0, 8, 0);
            deleteButton.Margin = new Padding(0, 0, 8, 0);
            panel.Controls.Add(actions, 0, 7);

            status.Name = "MacroStatus";
            status.Dock = DockStyle.Fill;
            status.ForeColor = Muted;
            status.Margin = Padding.Empty;
            panel.Controls.Add(status, 0, 8);
            return panel;
        }

        private static DataGridViewTextBoxColumn IntervalColumn(string name, string title, int width)
        {
            return new DataGridViewTextBoxColumn
            {
                Name = name, HeaderText = title, Width = width, MaxInputLength = 10,
                SortMode = DataGridViewColumnSortMode.NotSortable,
                DefaultCellStyle = new DataGridViewCellStyle { Alignment = DataGridViewContentAlignment.MiddleRight, Padding = new Padding(0, 0, 9, 0) }
            };
        }

        private static Label Label(string text)
        {
            return new Label { Text = text, AutoSize = true, Dock = DockStyle.Fill, Margin = Padding.Empty };
        }

        private static FlowLayoutPanel Row(params Control[] controls)
        {
            var row = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
            row.Controls.AddRange(controls);
            return row;
        }

        private static Button Button(string text, Action action, int width, bool primary = false)
        {
            var button = new Button
            {
                Text = text, Width = width, Height = 33, Margin = new Padding(0, 0, 8, 0),
                FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
                ForeColor = primary ? Color.White : Ink, BackColor = primary ? Accent : Color.White
            };
            button.FlatAppearance.BorderColor = primary ? Accent : Frame;
            button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(26, 62, 153) : Sidebar;
            button.Click += delegate { action(); };
            return button;
        }

        private void LoadSavedMacros()
        {
            string warning = null;
            try { macros = store.Load(); }
            catch (SerializationException) { warning = "Não foi possível ler as macros salvas. O arquivo original será preservado ao salvar."; }
            catch (IOException) { warning = "Não foi possível abrir o arquivo de macros."; }
            catch (UnauthorizedAccessException) { warning = "O Windows não permitiu abrir o arquivo de macros."; }

            RefreshMacroList();
            LoadEditor(macros.Count == 0 ? (Guid?)null : macros[0].Id);
            if (warning != null) ShowStatus(warning, true);
        }

        private void LoadEditor(Guid? id)
        {
            CancelCapture(false);
            var macro = macros.Find(item => item.Id == id);
            updating = true;
            editingId = id;
            nameBox.Text = macro == null ? "" : macro.Name;
            repeatBox.Checked = macro != null && macro.Repeat;
            SetEditorShortcut(macro == null ? null : macro.Shortcut);
            steps.Rows.Clear();
            if (macro != null)
            {
                foreach (var step in macro.Steps)
                {
                    int wait = step.EveryMs == 0 ? step.DelayMs : step.PauseAfterReleaseMs;
                    AddStep(step.Key, wait, step.EveryMs, step.BurstEveryMs);
                }
                SelectStep(0, 0);
            }

            UpdateMacroActions(macro);
            RestoreListSelection();
            updating = false;
            dirty = false;
            UpdateStepButtons();
            ShowDefaultStatus();
        }

        private void RefreshMacroList()
        {
            updating = true;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var macro in macros)
            {
                var item = new ListViewItem(new[] { macro.Name, MacroState(macro) });
                item.Tag = macro;
                list.Items.Add(item);
            }
            RestoreListSelection();
            list.EndUpdate();
            updating = false;
        }

        private void RestoreListSelection()
        {
            foreach (ListViewItem item in list.Items) item.Selected = ((MacroDefinition)item.Tag).Id == editingId;
        }

        private void SelectMacro()
        {
            if (updating || list.SelectedItems.Count == 0) return;
            var selected = ((MacroDefinition)list.SelectedItems[0].Tag).Id;
            if (selected == editingId) return;

            if (ConfirmChange()) LoadEditor(selected);
            else
            {
                updating = true;
                RestoreListSelection();
                updating = false;
            }
        }

        private void NewMacro()
        {
            if (!ConfirmChange()) return;
            LoadEditor(null);
            nameBox.Focus();
        }

        private bool ConfirmChange()
        {
            if (!CommitStepEdit()) return false;
            if (!dirty) return true;
            var answer = MessageBox.Show(this, "Salvar as alterações da macro?", Text, MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.Yes) return SaveEditor();
            return answer == DialogResult.No;
        }

        private bool SaveEditor()
        {
            if (capture != null) return ShowError("Pressione uma tecla para concluir a captura ou clique em Cancelar captura.");
            if (!CommitStepEdit()) return false;

            string name = nameBox.Text.Trim();
            if (name.Length == 0)
            {
                nameBox.Focus();
                return ShowError("Digite um nome para a macro.");
            }
            if (steps.Rows.Count == 0) return ShowError("Adicione pelo menos uma tecla ou um clique.");
            if (shortcut != null && ShortcutInUse(shortcut)) return ShowError("Essa tecla já está associada a outra macro.");

            var sequence = new List<MacroStep>();
            foreach (DataGridViewRow row in steps.Rows)
            {
                int every = 0;
                var interval = CellText(row, EveryColumn);
                if (interval.Length != 0 && (!int.TryParse(interval, NumberStyles.None, CultureInfo.InvariantCulture, out every) || every <= 0))
                {
                    return ShowInvalidInterval(row.Index, EveryColumn, "Em A cada (ms), use um inteiro maior que zero ou deixe a célula vazia.");
                }

                int delay;
                if (!int.TryParse(CellText(row, WaitColumn), NumberStyles.None, CultureInfo.InvariantCulture, out delay))
                {
                    return ShowInvalidInterval(row.Index, WaitColumn, "Em Espera após (ms), use um inteiro a partir de zero.");
                }

                int burst = 0;
                string taps = CellText(row, BurstColumn);
                if (taps.Length != 0 && !int.TryParse(taps, NumberStyles.None, CultureInfo.InvariantCulture, out burst))
                {
                    return ShowInvalidInterval(row.Index, BurstColumn, "Em Toque a cada (ms), use um número inteiro ou deixe vazio.");
                }
                if (burst > 0 && (every == 0 || burst >= delay))
                {
                    return ShowInvalidInterval(row.Index, BurstColumn, "Preencha A cada (ms) e use um intervalo de toque menor que Espera após (ms).");
                }

                sequence.Add(new MacroStep
                {
                    Key = (KeyStroke)row.Tag, DelayMs = every == 0 ? delay : 0,
                    EveryMs = every, PauseAfterReleaseMs = every == 0 ? 0 : delay, BurstEveryMs = burst
                });
            }

            var result = new List<MacroDefinition>(macros);
            int index = result.FindIndex(item => item.Id == editingId);
            var updated = new MacroDefinition
            {
                Id = editingId.HasValue ? editingId.Value : Guid.NewGuid(),
                Name = name, Shortcut = shortcut, Steps = sequence, Repeat = repeatBox.Checked,
                Disabled = index >= 0 && result[index].Disabled
            };
            if (index < 0) result.Add(updated);
            else result[index] = updated;
            if (!SaveMacros(result)) return false;

            playback.Reset(updated.Id);
            editingId = updated.Id;
            UpdateMacroActions(updated);
            RefreshMacroList();
            dirty = false;
            ShowDefaultStatus("Macro salva. ");
            return true;
        }

        private bool CommitStepEdit()
        {
            return steps.EndEdit() || ShowError("Conclua a edição do intervalo antes de continuar.");
        }

        private bool ShowInvalidInterval(int row, int column, string message)
        {
            SelectStep(row, column);
            steps.Focus();
            steps.BeginEdit(true);
            return ShowError(message);
        }

        private bool SaveMacros(List<MacroDefinition> result)
        {
            try { store.Save(result); }
            catch (IOException) { return ShowError("Não foi possível salvar as macros. Tente novamente."); }
            catch (UnauthorizedAccessException) { return ShowError("O Windows não permitiu salvar o arquivo de macros."); }
            catch (SerializationException) { return ShowError("Os dados da macro estão inválidos."); }

            macros = result;
            input.SetShortcuts(macros);
            return true;
        }

        private void UpdateMacroActions(MacroDefinition macro)
        {
            deleteButton.Enabled = macro != null;
            toggleEnabledButton.Enabled = macro != null && macro.Shortcut != null;
            toggleEnabledButton.Text = macro != null && macro.Disabled ? "Habilitar macro" : "Desativar macro";
        }

        private void ToggleEnabled()
        {
            int index = macros.FindIndex(macro => macro.Id == editingId);
            if (index < 0) return;

            CancelCapture(false);
            var current = macros[index];
            if (!SaveShortcutSettings(index, current.Shortcut, !current.Disabled)) return;

            ShowStatus(current.Disabled ? "Macro habilitada. Use o atalho para iniciar quando quiser."
                : "Macro desativada. O atalho está livre para uso normal.");
        }

        private void RemoveShortcut()
        {
            CancelCapture(false);
            int index = macros.FindIndex(macro => macro.Id == editingId);
            if (index >= 0 && macros[index].Shortcut != null && !SaveShortcutSettings(index, null, macros[index].Disabled)) return;

            SetEditorShortcut(null);
            ShowStatus(dirty ? "Atalho removido. Clique em Salvar para gravar as demais alterações."
                : "Atalho removido. A tecla ou o botão está livre para outra macro.");
        }

        private bool SaveShortcutSettings(int index, KeyStroke binding, bool disabled)
        {
            var current = macros[index];
            var updated = new MacroDefinition
            {
                Id = current.Id, Name = current.Name, Shortcut = binding, Steps = current.Steps,
                Repeat = current.Repeat, Disabled = disabled
            };
            var result = new List<MacroDefinition>(macros);
            result[index] = updated;
            if (!SaveMacros(result)) return false;

            playback.Reset(updated.Id);
            UpdateMacroActions(updated);
            RefreshMacroList();
            return true;
        }

        private void DeleteMacro()
        {
            if (!editingId.HasValue) return;
            var id = editingId.Value;
            var macro = macros.Find(item => item.Id == id);
            var answer = MessageBox.Show(this, "Excluir a macro “" + macro.Name + "”?", Text, MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes || !SaveMacros(macros.Where(item => item.Id != id).ToList())) return;

            playback.Reset(id);
            RefreshMacroList();
            LoadEditor(macros.Count == 0 ? (Guid?)null : macros[0].Id);
            ShowStatus("Macro excluída.");
        }

        private void BeginCapture(bool forShortcut)
        {
            if (!keyboardReady) return;
            bool cancel = capture != null && capturingShortcut == forShortcut;
            CancelCapture(cancel);
            if (cancel) return;

            capturingShortcut = forShortcut;
            KeyCapture request = null;
            request = new KeyCapture(key => OnUi(() => AcceptKey(request, key, forShortcut)), forShortcut && input.MouseReady);
            capture = request;
            input.SetCapture(request);
            (forShortcut ? bindButton : addButton).Text = "Cancelar captura";
            ShowStatus(forShortcut
                ? (input.MouseReady ? "Pressione uma tecla ou um botão lateral do mouse." : "Pressione a tecla de ativação e pausa.")
                : "Pressione a tecla que deseja adicionar à sequência.");
        }

        private void AcceptKey(KeyCapture request, KeyStroke key, bool forShortcut)
        {
            if (capture != request) return;
            CancelCapture(false);

            if (forShortcut)
            {
                if (!key.CanBind)
                {
                    ShowError("Escolha uma tecla, como F8, ou um botão lateral do mouse.");
                    return;
                }
                if (ShortcutInUse(key))
                {
                    ShowError(NativeKeyboard.DisplayName(key) + " já está associada a outra macro.");
                    return;
                }

                SetEditorShortcut(key);
                MarkEdited();
            }
            else
            {
                if (!key.CanSend)
                {
                    ShowError("Essa tecla não pode ser usada na sequência.");
                    return;
                }

                AddAction(key);
                return;
            }
            ShowDefaultStatus();
        }

        private void ShowClickMenu()
        {
            CancelCapture(true);
            clickMenu.Show(addClickButton, new Point(0, addClickButton.Height));
        }

        private void AddAction(KeyStroke key)
        {
            if (!CommitStepEdit()) return;
            AddStep(key, DefaultDelayMs, 0, 0);
            SelectStep(steps.Rows.Count - 1, WaitColumn);
            MarkEdited();
            ShowDefaultStatus();
        }

        private bool ShortcutInUse(KeyStroke key)
        {
            return macros.Any(macro => macro.Id != editingId && macro.Shortcut != null && macro.Shortcut.Identity == key.Identity);
        }

        private void SetEditorShortcut(KeyStroke key)
        {
            shortcut = key;
            shortcutLabel.Text = NativeKeyboard.DisplayName(key);
            removeShortcutButton.Enabled = key != null;
        }

        private void CancelCapture(bool showHint)
        {
            if (capture == null) return;
            input.SetCapture(null);
            capture = null;
            bindButton.Text = "Associar tecla";
            addButton.Text = "Adicionar tecla";
            if (showHint) ShowDefaultStatus();
        }

        private void AddStep(KeyStroke key, int delay, int every, int burst)
        {
            string interval = every > 0 ? every.ToString(CultureInfo.InvariantCulture) : "";
            string taps = burst > 0 ? burst.ToString(CultureInfo.InvariantCulture) : "";
            int index = steps.Rows.Add(NativeKeyboard.DisplayName(key), delay.ToString(CultureInfo.InvariantCulture), interval, taps);
            steps.Rows[index].Tag = key;
        }

        private static string CellText(DataGridViewRow row, int column)
        {
            return Convert.ToString(row.Cells[column].Value, CultureInfo.InvariantCulture).Trim();
        }

        private void SelectStep(int index, int column)
        {
            steps.CurrentCell = steps.Rows[index].Cells[column];
            steps.Rows[index].Selected = true;
            UpdateStepButtons();
        }

        private void MoveStep(int direction)
        {
            if (!CommitStepEdit()) return;
            if (steps.CurrentRow == null) return;
            var row = steps.CurrentRow;
            int destination = row.Index + direction;
            if (destination < 0 || destination >= steps.Rows.Count) return;

            var key = (KeyStroke)row.Tag;
            object name = row.Cells[0].Value;
            object delay = row.Cells[WaitColumn].Value;
            object every = row.Cells[EveryColumn].Value;
            object burst = row.Cells[BurstColumn].Value;
            steps.Rows.RemoveAt(row.Index);
            steps.Rows.Insert(destination, name, delay, every, burst);
            steps.Rows[destination].Tag = key;
            SelectStep(destination, 0);
            MarkEdited();
        }

        private void RemoveStep()
        {
            if (!CommitStepEdit()) return;
            if (steps.CurrentRow == null) return;
            steps.Rows.RemoveAt(steps.CurrentRow.Index);
            UpdateStepButtons();
            MarkEdited();
        }

        private void UpdateStepButtons()
        {
            var row = steps.CurrentRow;
            upButton.Enabled = row != null && row.Index > 0;
            downButton.Enabled = row != null && row.Index + 1 < steps.Rows.Count;
            removeButton.Enabled = row != null;
        }

        private void ToggleMacro(Guid id)
        {
            var macro = macros.Find(item => item.Id == id);
            if (macro != null && !macro.Disabled && macro.Shortcut != null) playback.Toggle(macro);
        }

        private void RefreshStates()
        {
            foreach (ListViewItem item in list.Items) item.SubItems[1].Text = MacroState((MacroDefinition)item.Tag);
        }

        private string MacroState(MacroDefinition macro)
        {
            if (macro.Shortcut == null) return "Sem atalho";
            return macro.Disabled ? "Desativada" : playback.State(macro.Id);
        }

        private void MarkEdited()
        {
            if (updating || dirty) return;
            dirty = true;
            ShowDefaultStatus();
        }

        private void ShowDefaultStatus(string prefix = "")
        {
            string hint;
            if (dirty) hint = "Alterações pendentes. Clique em Salvar.";
            else if (!editingId.HasValue) hint = "Adicione teclas ou cliques, defina os intervalos e salve a macro.";
            else if (shortcut == null) hint = "Associe um atalho quando quiser executar esta macro.";
            else if (macros.Any(macro => macro.Id == editingId && macro.Disabled)) hint = "Clique em Habilitar macro para voltar a usar o atalho.";
            else hint = "Com a janela de destino em foco, use o atalho para iniciar ou pausar.";
            ShowStatus(prefix + hint);
        }

        private bool ShowError(string message)
        {
            ShowStatus(message, true);
            return false;
        }

        private void ShowStatus(string message, bool error = false)
        {
            status.Text = message;
            status.ForeColor = error ? Error : Muted;
        }

        private void OnUi(Action action)
        {
            if (closing || !IsHandleCreated) return;
            try { BeginInvoke(action); }
            catch (InvalidOperationException) { }
        }
    }
}
