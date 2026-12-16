.class public Lcom/ifruitrevival/LabelFit;
.super Ljava/lang/Object;
.source "LabelFit.java"

# Called at the start of andLabelImpl.onDraw. The app gives many labels a fixed width taken from
# its 2019 layout; with current Android fonts some texts are a little wider and their end was cut
# off ("Suas placas", "INICIAR SESSAO"). When a one-line text is too wide by at most 40%, its
# letters are narrowed (setTextScaleX) just enough to fit. Longer texts are paragraphs that wrap,
# so they are left alone. Returns true when the scale changed, so the caller redraws its cache.
#
# static boolean fit(TextView v) {
#     int avail = v.getWidth() - v.getCompoundPaddingLeft() - v.getCompoundPaddingRight();
#     if (avail <= 0) return false;
#     CharSequence t = v.getText(); if (t == null) return false;
#     String s = t.toString(); if (s.indexOf('\n') >= 0) return false;
#     Paint p = v.getPaint(); float old = p.getTextScaleX();
#     p.setTextScaleX(1f); float w = p.measureText(s); p.setTextScaleX(old);
#     float scale = 1f;
#     if (w > avail && w <= avail * 1.4f) scale = avail / w;
#     if (Math.abs(scale - old) < 0.005f) return false;
#     v.setTextScaleX(scale);
#     return true;
# }

.method public constructor <init>()V
    .locals 0

    invoke-direct {p0}, Ljava/lang/Object;-><init>()V

    return-void
.end method

.method public static fit(Landroid/widget/TextView;)Z
    .locals 7

    const/4 v6, 0x0

    invoke-virtual {p0}, Landroid/widget/TextView;->getWidth()I

    move-result v0

    invoke-virtual {p0}, Landroid/widget/TextView;->getCompoundPaddingLeft()I

    move-result v1

    sub-int/2addr v0, v1

    invoke-virtual {p0}, Landroid/widget/TextView;->getCompoundPaddingRight()I

    move-result v1

    sub-int/2addr v0, v1

    if-gtz v0, :has_room

    return v6

    :has_room
    invoke-virtual {p0}, Landroid/widget/TextView;->getText()Ljava/lang/CharSequence;

    move-result-object v1

    if-nez v1, :has_text

    return v6

    :has_text
    invoke-interface {v1}, Ljava/lang/CharSequence;->toString()Ljava/lang/String;

    move-result-object v1

    const/16 v2, 0xa

    invoke-virtual {v1, v2}, Ljava/lang/String;->indexOf(I)I

    move-result v2

    if-ltz v2, :one_line

    return v6

    :one_line
    invoke-virtual {p0}, Landroid/widget/TextView;->getPaint()Landroid/text/TextPaint;

    move-result-object v2

    invoke-virtual {v2}, Landroid/graphics/Paint;->getTextScaleX()F

    move-result v3

    const/high16 v4, 0x3f800000    # 1.0f

    invoke-virtual {v2, v4}, Landroid/graphics/Paint;->setTextScaleX(F)V

    invoke-virtual {v2, v1}, Landroid/graphics/Paint;->measureText(Ljava/lang/String;)F

    move-result v5

    invoke-virtual {v2, v3}, Landroid/graphics/Paint;->setTextScaleX(F)V

    # v0 = room as a float, v4 = new scale (starts at 1.0), v3 = old scale
    int-to-float v0, v0

    cmpl-float v1, v5, v0

    if-lez v1, :compare

    const v1, 0x3fb33333    # 1.4f

    mul-float/2addr v1, v0

    cmpl-float v1, v5, v1

    if-gtz v1, :compare

    div-float v4, v0, v5

    :compare
    sub-float v1, v4, v3

    invoke-static {v1}, Ljava/lang/Math;->abs(F)F

    move-result v1

    const v2, 0x3ba3d70a    # 0.005f

    cmpg-float v1, v1, v2

    if-gez v1, :apply

    return v6

    :apply
    invoke-virtual {p0, v4}, Landroid/widget/TextView;->setTextScaleX(F)V

    const/4 v0, 0x1

    return v0
.end method
