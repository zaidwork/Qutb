import { Component, type ErrorInfo, type ReactNode } from 'react';

interface ErrorBoundaryProps {
  children: ReactNode;
}

interface ErrorBoundaryState {
  hasError: boolean;
  errorMessage: string;
}

export class ErrorBoundary extends Component<ErrorBoundaryProps, ErrorBoundaryState> {
  state: ErrorBoundaryState = {
    hasError: false,
    errorMessage: '',
  };

  static getDerivedStateFromError(error: Error): ErrorBoundaryState {
    return {
      hasError: true,
      errorMessage: error?.message || 'حدث خطأ غير متوقع في عرض الواجهة.',
    };
  }

  componentDidCatch(error: Error, info: ErrorInfo): void {
    console.error('[VividPulse Portal ErrorBoundary]', error, info.componentStack);
  }

  private handleReset = () => {
    this.setState({ hasError: false, errorMessage: '' });
  };

  private handleReload = () => {
    window.location.reload();
  };

  render(): ReactNode {
    if (!this.state.hasError) {
      return this.props.children;
    }

    return (
      <div
        dir="rtl"
        style={{
          minHeight: '100vh',
          display: 'flex',
          alignItems: 'center',
          justifyContent: 'center',
          padding: 24,
          background: '#f8fafc',
          color: '#0f172a',
          fontFamily: 'system-ui, -apple-system, sans-serif',
        }}
      >
        <div
          style={{
            maxWidth: 460,
            width: '100%',
            background: '#ffffff',
            borderRadius: 20,
            padding: 24,
            border: '1px solid #e2e8f0',
            boxShadow: '0 20px 50px rgba(15, 23, 42, 0.08)',
            textAlign: 'center',
          }}
        >
          <div style={{ fontSize: 34, marginBottom: 10 }}>⚠️</div>
          <h2 style={{ margin: '0 0 8px 0', fontSize: 18, fontWeight: 800 }}>
            تعذر عرض هذه الصفحة مؤقتاً
          </h2>
          <p style={{ margin: '0 0 14px 0', fontSize: 13, color: '#64748b', lineHeight: 1.6 }}>
            تم عزل الخطأ تلقائياً لحماية بيانات جلستك. يمكنك المحاولة مجدداً أو إعادة تحميل البوابة.
          </p>
          <div
            dir="ltr"
            style={{
              background: '#f1f5f9',
              padding: 10,
              borderRadius: 10,
              fontSize: 11.5,
              color: '#475569',
              marginBottom: 16,
              wordBreak: 'break-word',
            }}
          >
            {this.state.errorMessage}
          </div>
          <div style={{ display: 'flex', gap: 10, justifyContent: 'center' }}>
            <button
              type="button"
              onClick={this.handleReset}
              style={{
                padding: '9px 16px',
                borderRadius: 10,
                border: '1px solid #cbd5e1',
                background: '#ffffff',
                fontWeight: 700,
                cursor: 'pointer',
              }}
            >
              محاولة المتابعة
            </button>
            <button
              type="button"
              onClick={this.handleReload}
              style={{
                padding: '9px 18px',
                borderRadius: 10,
                border: 'none',
                background: '#1e40af',
                color: '#ffffff',
                fontWeight: 700,
                cursor: 'pointer',
              }}
            >
              إعادة تحميل البوابة
            </button>
          </div>
        </div>
      </div>
    );
  }
}
