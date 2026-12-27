<%@ Page Language="C#" AutoEventWireup="true" CodeBehind="Default.aspx.cs" Inherits="SampleWeb.DefaultPage" %>
<!DOCTYPE html>
<html lang="zh-Hant">
<head runat="server">
    <meta charset="utf-8" />
    <title>.NET Framework log 範例</title>
</head>
<body>
    <form id="form1" runat="server">
        <h1>.NET Framework log 範例</h1>
        <p>目前使用者：<asp:Literal ID="CurrentUser" runat="server" Mode="Encode" /></p>
        <p>
            <asp:Button ID="SignInButton" runat="server" Text="以 demo.user 登入" OnClick="SignIn_Click" />
            <asp:Button ID="SignOutButton" runat="server" Text="登出" OnClick="SignOut_Click" />
        </p>
        <h2>Web Forms</h2>
        <p>
            <asp:Button ID="CreateButton" runat="server" Text="建立訂單（Information）" OnClick="Create_Click" />
            <asp:Button ID="LowStockButton" runat="server" Text="庫存不足（Warning）" OnClick="LowStock_Click" />
            <asp:Button ID="FailButton" runat="server" Text="未處理的錯誤（Error）" OnClick="Fail_Click" />
        </p>
        <p><asp:Literal ID="Result" runat="server" Mode="Encode" /></p>
        <h2>Web API</h2>
        <ul>
            <li><a href="/api/orders/A1001">查詢訂單</a></li>
            <li><a href="/api/orders/missing">查詢不存在的訂單（Warning）</a></li>
            <li><a href="/api/orders/broken">未處理的錯誤（Error）</a></li>
        </ul>
    </form>
</body>
</html>
