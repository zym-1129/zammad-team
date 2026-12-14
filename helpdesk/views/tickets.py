from django.contrib import messages
from django.contrib.auth.decorators import login_required
from django.core.paginator import Paginator
from django.db.models import Count, Q
from django.http import FileResponse, Http404
from django.shortcuts import get_object_or_404, redirect, render
from django.views.decorators.http import require_http_methods
from helpdesk import forms, services
from helpdesk.models import Attachment, Rating, Ticket


def business_error(request, error, ticket_id=None):
    return render(request, "error.html", {"message": error.message, "ticket_id": ticket_id}, status=error.status)


@login_required
def dashboard(request):
    scope = services.visible_tickets(request.user)
    counts = {item["status"]: item["count"] for item in scope.values("status").annotate(count=Count("id"))}
    stats = [("全部工单", sum(counts.values()), ""), ("待处理", counts.get("pending", 0), "pending"),
             ("处理中", counts.get("processing", 0), "processing"), ("已完成", counts.get("completed", 0), "completed")]
    return render(request, "helpdesk/dashboard.html", {"stats": stats, "tickets": scope[:6], "section": "dashboard"})


@login_required
def ticket_list(request, mode="mine"):
    if mode == "all" and not request.user.is_operator:
        return business_error(request, services.BusinessError("只有处理人员可以打开工单管理。", 403))
    scope = services.visible_tickets(request.user)
    if mode == "mine":
        scope = scope.filter(creator=request.user)
    query = request.GET.get("q", "").strip()[:150]
    status = request.GET.get("status", "")
    if query:
        scope = scope.filter(Q(number__icontains=query) | Q(title__icontains=query))
    if status in Ticket.Status.values:
        scope = scope.filter(status=status)
    else:
        status = ""
    return render(request, "helpdesk/ticket_list.html", {"page": Paginator(scope, 20).get_page(request.GET.get("page")),
        "query": query, "filter_status": status, "statuses": Ticket.Status.choices, "mode": mode, "section": mode})


@login_required
@require_http_methods(["GET", "POST"])
def ticket_create(request):
    form = forms.CreateTicketForm(request.POST or None, request.FILES or None)
    if request.method == "POST" and form.is_valid():
        try:
            ticket = services.create_ticket(request.user.pk, form.cleaned_data)
        except services.BusinessError as error:
            return business_error(request, error)
        messages.success(request, "工单已提交，等待处理人员接单。")
        return redirect("ticket_detail", ticket_id=ticket.pk)
    return render(request, "helpdesk/ticket_form.html", {"form": form, "section": "create"})


@login_required
@require_http_methods(["GET", "POST"])
def ticket_detail(request, ticket_id):
    try:
        ticket = services.get_ticket(request.user, ticket_id)
    except services.BusinessError as error:
        return business_error(request, error)
    version = {"version": ticket.version}
    action_forms = {
        "claim": forms.VersionForm(initial=version),
        "reply": forms.ReplyForm(initial=version),
        "finish": forms.FinishForm(initial=version),
        "priority": forms.PriorityForm(initial={**version, "priority": ticket.priority}),
        "assign": forms.AssignForm(initial={**version, "owner": ticket.owner_id}),
        "rate": forms.RatingForm(),
    }
    for action_name, action_form in action_forms.items():
        action_form.auto_id = action_name + "_%s"
    handlers = {"claim": services.claim_ticket, "reply": services.add_reply, "finish": services.finish_ticket,
                "priority": services.change_priority, "assign": services.reassign_ticket, "rate": services.rate_ticket}
    if request.method == "POST":
        action = request.POST.get("action")
        if action not in action_forms:
            return business_error(request, services.BusinessError("操作不存在。", 400), ticket.pk)
        form = type(action_forms[action])(request.POST, request.FILES, auto_id=action + "_%s")
        action_forms[action] = form
        if form.is_valid():
            try:
                if action == "claim":
                    handlers[action](request.user.pk, ticket.pk, form.cleaned_data["version"])
                else:
                    handlers[action](request.user.pk, ticket.pk, form.cleaned_data)
            except services.BusinessError as error:
                return business_error(request, error, ticket.pk)
            messages.success(request, {"claim": "接单成功。", "reply": "回复已发送。", "finish": "工单已完成。",
                "priority": "优先级已保存。", "assign": "负责人已更新。", "rate": "评价已提交，谢谢你的反馈。"}[action])
            return redirect("ticket_detail", ticket_id=ticket.pk)
    rating = Rating.objects.filter(ticket=ticket).first()
    editable = ticket.status != "completed"
    return render(request, "helpdesk/ticket_detail.html", {"ticket": ticket, "action_forms": action_forms,
        "replies": ticket.replies.select_related("author").prefetch_related("attachments"),
        "initial_attachments": ticket.attachments.filter(reply__isnull=True), "rating": rating,
        "can_reply": services.can_reply(request.user, ticket),
        "can_claim": request.user.is_operator and ticket.status == "pending",
        "can_process": services.can_process(request.user, ticket) and ticket.status == "processing",
        "can_priority": services.can_process(request.user, ticket) and editable,
        "can_assign": request.user.role == "admin" and ticket.status == "processing",
        "can_rate": request.user.pk == ticket.creator_id and not editable and rating is None,
        "section": "all" if request.user.is_operator else "mine"})


@login_required
def attachment(request, attachment_id):
    item = get_object_or_404(Attachment.objects.select_related("ticket"), pk=attachment_id)
    try:
        services.get_ticket(request.user, item.ticket_id)
    except services.BusinessError:
        raise Http404
    try:
        response = FileResponse(item.file.open("rb"), content_type=item.content_type,
            filename=f"screenshot-{item.pk}.{'png' if item.content_type == 'image/png' else 'jpg'}")
    except FileNotFoundError:
        raise Http404
    response["X-Content-Type-Options"] = "nosniff"
    return response
