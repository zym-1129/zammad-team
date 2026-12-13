from django.contrib.auth.views import LoginView, LogoutView
from django.urls import path
from .forms import LoginForm
from .views import accounts, tickets

urlpatterns = [
    path("", tickets.dashboard, name="dashboard"),
    path("accounts/login/", LoginView.as_view(template_name="accounts/login.html", authentication_form=LoginForm, redirect_authenticated_user=True), name="login"),
    path("accounts/logout/", LogoutView.as_view(), name="logout"),
    path("tickets/", tickets.ticket_list, name="ticket_list"),
    path("tickets/manage/", tickets.ticket_list, {"mode": "all"}, name="ticket_manage"),
    path("tickets/new/", tickets.ticket_create, name="ticket_create"),
    path("tickets/<int:ticket_id>/", tickets.ticket_detail, name="ticket_detail"),
    path("attachments/<int:attachment_id>/", tickets.attachment, name="attachment"),
    path("members/", accounts.account_list, name="account_list"),
    path("members/new/", accounts.account_create, name="account_create"),
    path("members/<int:user_id>/", accounts.account_edit, name="account_edit"),
    path("members/<int:user_id>/password/", accounts.account_edit, {"reset": True}, name="account_password"),
]
