using System.ComponentModel;
using System.Windows;
using FireDetectionTemplate.ViewModels;

namespace FireDetectionTemplate.Views;

/// <summary>
/// 메인 셸 창입니다. 창 닫기를 ViewModel의 종료 확인에 연결하는 것 외의 로직은 두지 않습니다.
/// </summary>
public partial class MainWindow : Window
{
    private MainViewModel? _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_viewModel != null)
        {
            _viewModel.CloseRequested -= OnCloseRequested;
        }

        _viewModel = e.NewValue as MainViewModel;

        if (_viewModel != null)
        {
            _viewModel.CloseRequested += OnCloseRequested;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // X 버튼·Alt+F4로 닫으려 할 때도 종료 확인을 거친다.
        if (_viewModel is { CanClose: false })
        {
            e.Cancel = true;
            _viewModel.RequestCloseCommand.Execute(null);
        }

        base.OnClosing(e);
    }

    private void OnCloseRequested(object? sender, EventArgs e) => Close();
}
