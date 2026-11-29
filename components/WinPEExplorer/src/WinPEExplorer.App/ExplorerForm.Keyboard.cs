namespace WinPEExplorer.App;

/// <summary>Keyboard shortcuts for the window and the address box.</summary>
internal sealed partial class ExplorerForm
{
    private void AddressBoxOnKeyDown(object? sender, KeyEventArgs eventArgs) => UiTask.Run(this, () => AddressKeyAsync(eventArgs));

    private void ExplorerFormOnKeyDown(object? sender, KeyEventArgs eventArgs) => UiTask.Run(this, () => WindowKeyAsync(eventArgs));

    // Each runs synchronously up to its first await, so SuppressKeyPress and Handled take effect.
    private async Task AddressKeyAsync(KeyEventArgs eventArgs)
    {
        if (eventArgs.KeyCode == Keys.Enter)
        {
            eventArgs.SuppressKeyPress = true;
            await NavigateFromAddressAsync().ConfigureAwait(true);
        }
        else if (eventArgs.KeyCode == Keys.Escape)
        {
            eventArgs.SuppressKeyPress = true;
            _addressBox.AddressText = _currentLocation?.FullPath ?? ThisPcLocation;

            _fileList.Focus();
        }
    }

    private async Task WindowKeyAsync(KeyEventArgs eventArgs)
    {
        if (eventArgs.Control)
        {
            switch (eventArgs.KeyCode)
            {
                case Keys.N when eventArgs.Shift && !_addressBox.Editor.Focused && !_searchBox.Editor.Focused:
                    eventArgs.SuppressKeyPress = true;
                    await CreateFolderAsync().ConfigureAwait(true);
                    return;

                case Keys.L:
                    _addressBox.BeginEdit();
                    eventArgs.SuppressKeyPress = true;
                    return;
                case Keys.T:
                    eventArgs.SuppressKeyPress = true;
                    await AddTabAsync().ConfigureAwait(true);
                    return;
                case Keys.W:
                    eventArgs.SuppressKeyPress = true;
                    await CloseTabAsync(_activeTab).ConfigureAwait(true);
                    return;
                case Keys.Tab:
                    eventArgs.SuppressKeyPress = true;
                    var index = _tabs.IndexOf(_activeTab);
                    await SwitchTabAsync(_tabs[(index + (eventArgs.Shift ? _tabs.Count - 1 : 1)) % _tabs.Count]).ConfigureAwait(true);
                    return;
                case Keys.F:
                    _searchBox.Editor.Focus();
                    eventArgs.SuppressKeyPress = true;
                    return;
                case Keys.A when !_addressBox.Editor.Focused && !_searchBox.Editor.Focused:
                    eventArgs.SuppressKeyPress = true;
                    _fileList.BeginUpdate();
                    foreach (ListViewItem item in _fileList.Items)
                    {
                        item.Selected = true;
                    }

                    _fileList.EndUpdate();
                    _fileList.Focus();
                    return;
                case Keys.C when !_addressBox.Editor.Focused && !_searchBox.Editor.Focused:
                    StageSelected(move: false);
                    eventArgs.SuppressKeyPress = true;
                    return;
                case Keys.X when !_addressBox.Editor.Focused && !_searchBox.Editor.Focused:
                    StageSelected(move: true);
                    eventArgs.SuppressKeyPress = true;
                    return;
                case Keys.V when !_addressBox.Editor.Focused && !_searchBox.Editor.Focused:
                    eventArgs.SuppressKeyPress = true;
                    await PasteStagedAsync().ConfigureAwait(true);
                    return;
            }
        }

        switch (eventArgs.KeyCode)
        {
            case Keys.F5:
                eventArgs.Handled = true;
                await RefreshCurrentAsync().ConfigureAwait(true);
                break;
            case Keys.F2:
                eventArgs.Handled = true;
                await RenameSelectedAsync().ConfigureAwait(true);
                break;
            case Keys.Delete:
                eventArgs.Handled = true;
                await DeleteSelectedAsync().ConfigureAwait(true);
                break;
            case Keys.Back when !_addressBox.Editor.Focused:
                eventArgs.Handled = true;
                await GoBackAsync().ConfigureAwait(true);
                break;
            case Keys.Left when eventArgs.Alt:
                eventArgs.Handled = true;
                await GoBackAsync().ConfigureAwait(true);
                break;
            case Keys.Right when eventArgs.Alt:
                eventArgs.Handled = true;
                await GoForwardAsync().ConfigureAwait(true);
                break;
            case Keys.Up when eventArgs.Alt:
                eventArgs.Handled = true;
                await GoUpAsync().ConfigureAwait(true);
                break;
        }
    }
}
